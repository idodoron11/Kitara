#include "ka_deck.h"

#define NO_END UINT64_MAX

int ka_deck_init(ka_deck* deck, uint32_t channels, uint32_t capacityFrames, uint32_t spareFrames)
{
    atomic_init(&deck->end, NO_END);
    atomic_init(&deck->expectsData, 0);
    return ka_ring_init(&deck->ring, channels, capacityFrames, spareFrames);
}

void ka_deck_uninit(ka_deck* deck)
{
    ka_ring_uninit(&deck->ring);
}

/* Before the frames: a consumer that reads those sees this too (it asks for the end after reading). */
static void reopen(ka_deck* deck)
{
    atomic_store(&deck->end, NO_END);
}

uint32_t ka_deck_write(ka_deck* deck, const float* frames, uint32_t frameCount)
{
    reopen(deck);
    uint32_t written = ka_ring_write(&deck->ring, frames, frameCount);
    if (written) atomic_store(&deck->expectsData, 1);
    return written;
}

uint32_t ka_deck_flush(ka_deck* deck, const float* frames, uint32_t frameCount, int consumerRuns)
{
    uint32_t written;
    reopen(deck);
    if (consumerRuns) {
        written = ka_ring_flush(&deck->ring, frames, frameCount);
    } else {
        ka_ring_discard(&deck->ring);
        written = ka_ring_write(&deck->ring, frames, frameCount);
    }
    if (written) atomic_store(&deck->expectsData, 1);
    return written;
}

void ka_deck_end(ka_deck* deck, int complete)
{
    atomic_store(&deck->expectsData, 0);
    atomic_store(&deck->end, complete ? atomic_load(&deck->ring.writePos) : NO_END);
}

int ka_deck_is_over(ka_deck* deck)
{
    return ka_ring_read_position(&deck->ring) == atomic_load(&deck->end);
}

int ka_deck_expects_data(ka_deck* deck)
{
    return atomic_load(&deck->expectsData);
}

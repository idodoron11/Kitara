#include "ka_deck.h"

#include <string.h>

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

uint64_t ka_deck_left(ka_deck* deck)
{
    uint64_t end = atomic_load(&deck->end);
    if (end == NO_END) return ka_deck_expects_data(deck) ? UINT64_MAX : ka_ring_readable(&deck->ring);
    uint64_t next = ka_ring_next_position(&deck->ring);
    return end > next ? end - next : 0;
}

uint32_t ka_deck_ready(ka_deck* deck, uint32_t frameCount)
{
    int expects = ka_deck_expects_data(deck); /* first: when it doesn't, every frame there is can be read */
    uint32_t readable = ka_ring_readable(&deck->ring);
    if (readable == 0 && !expects) return frameCount;
    return readable < frameCount ? readable : frameCount;
}

void ka_deck_read_ready(ka_deck* deck, float* dst, uint32_t frameCount)
{
    uint32_t got = ka_ring_read(&deck->ring, dst, frameCount);
    uint32_t channels = deck->ring.channels;
    memset(dst + (size_t)got * channels, 0, (size_t)(frameCount - got) * channels * sizeof(float));
}

void ka_deck_read_held(ka_deck* deck, float* dst, uint32_t frameCount, float* last)
{
    uint32_t channels = deck->ring.channels;
    uint32_t got = ka_ring_read(&deck->ring, dst, frameCount);
    if (got) memcpy(last, dst + (size_t)(got - 1) * channels, channels * sizeof(float));
    for (; got < frameCount; got++) memcpy(dst + (size_t)got * channels, last, channels * sizeof(float));
}

int ka_deck_expects_data(ka_deck* deck)
{
    return atomic_load(&deck->expectsData);
}

#include "ka_deck.h"

#include <string.h>

#define NO_END UINT64_MAX
#define NOT_HEARD UINT64_MAX

int ka_deck_init(ka_deck* deck, uint32_t channels, uint32_t capacityFrames, uint32_t spareFrames)
{
    atomic_init(&deck->end, NO_END);
    atomic_init(&deck->expectsData, 0);
    atomic_init(&deck->start, 0);
    atomic_init(&deck->breaksOff, 0);
    deck->fallFrames = 0;
    deck->heardStart = NOT_HEARD;
    return ka_ring_init(&deck->ring, channels, capacityFrames, spareFrames);
}

void ka_deck_uninit(ka_deck* deck)
{
    ka_ring_uninit(&deck->ring);
}

/* Before the frames: a consumer that reads those sees this too (it asks for the end after reading). */
static void reopen(ka_deck* deck)
{
    atomic_store(&deck->breaksOff, 0);
    atomic_store(&deck->end, NO_END);
}

int ka_deck_resize(ka_deck* deck, uint32_t capacityFrames)
{
    return ka_ring_resize(&deck->ring, capacityFrames);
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
    atomic_store(&deck->start, atomic_load(&deck->ring.writePos)); /* first: a read that finds the new frames knows them */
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
    atomic_store(&deck->breaksOff, !complete);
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

uint32_t ka_deck_read_ready(ka_deck* deck, float* dst, uint32_t frameCount)
{
    uint32_t got = ka_ring_read(&deck->ring, dst, frameCount);
    uint32_t channels = deck->ring.channels;
    memset(dst + (size_t)got * channels, 0, (size_t)(frameCount - got) * channels * sizeof(float));
    return got;
}

uint32_t ka_deck_read_held(ka_deck* deck, float* dst, uint32_t frameCount, float* last)
{
    uint32_t channels = deck->ring.channels;
    uint32_t got = ka_ring_read(&deck->ring, dst, frameCount);
    if (got) memcpy(last, dst + (size_t)(got - 1) * channels, channels * sizeof(float));
    for (uint32_t i = got; i < frameCount; i++) memcpy(dst + (size_t)i * channels, last, channels * sizeof(float));
    return got;
}

float ka_deck_fall_silent(ka_deck* deck, float* frames, uint32_t got, uint32_t rampFrames)
{
    if (!atomic_load(&deck->breaksOff)) {
        deck->fallFrames = 0;
        return 1.0f;
    }
    uint32_t left = ka_ring_readable(&deck->ring); /* after these */
    if (deck->fallFrames == 0) deck->fallFrames = left + got < rampFrames ? left + got : rampFrames;
    float level = 1.0f;
    for (uint32_t i = 0; i < got; i++) {
        uint32_t after = left + got - 1 - i;
        if (after >= deck->fallFrames) continue;
        level = (float)after / (float)deck->fallFrames;
        for (uint32_t c = 0; c < deck->ring.channels; c++) frames[(size_t)i * deck->ring.channels + c] *= level;
    }
    return level;
}

int ka_deck_has_new_stream(ka_deck* deck, uint32_t got, uint32_t* first)
{
    uint64_t start = atomic_load(&deck->start);
    uint64_t next = ka_ring_read_position(&deck->ring);
    if (start == deck->heardStart || next < start) return 0; /* the same one, or its flush is still to come */
    deck->heardStart = start;
    *first = next - start < got ? got - (uint32_t)(next - start) : 0;
    return 1;
}

void ka_deck_goes_on(ka_deck* deck)
{
    deck->heardStart = atomic_load(&deck->start);
}

int ka_deck_expects_data(ka_deck* deck)
{
    return atomic_load(&deck->expectsData);
}

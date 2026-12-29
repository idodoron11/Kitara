#include "ka_ring.h"

#include <stdlib.h>
#include <string.h>

#define KA_LOAD(p, order) atomic_load_explicit(p, order)
#define KA_STORE(p, v, order) atomic_store_explicit(p, v, order)
#define ACQUIRE memory_order_acquire
#define RELEASE memory_order_release
#define RELAXED memory_order_relaxed

int ka_ring_init(ka_ring* ring, uint32_t channels, uint32_t capacityFrames, uint32_t spareFrames)
{
    ring->data = NULL;
    ring->channels = ring->capacity = ring->slots = 0;
    atomic_init(&ring->writePos, 0);
    atomic_init(&ring->readPos, 0);
    atomic_init(&ring->flushPos, 0);
    atomic_init(&ring->reading, 0);
    if (channels == 0 || capacityFrames == 0) return 1;
    ring->data = (float*)calloc((size_t)channels * ((size_t)capacityFrames + spareFrames), sizeof(float));
    if (!ring->data) return 1;
    ring->channels = channels;
    ring->capacity = capacityFrames;
    ring->slots = capacityFrames + spareFrames;
    return 0;
}

void ka_ring_uninit(ka_ring* ring)
{
    free(ring->data);
    ring->data = NULL;
    ring->capacity = ring->slots = 0;
}

/* Copies frameCount frames between the ring slot of position pos and buf, splitting the copy
 * where it runs past the end of the ring. */
static void copy_frames(ka_ring* ring, uint64_t pos, float* buf, uint32_t frameCount, int toRing)
{
    uint32_t start = (uint32_t)(pos % ring->slots);
    uint32_t first = ring->slots - start;
    if (first > frameCount) first = frameCount;
    size_t frameBytes = (size_t)ring->channels * sizeof(float);
    float* slot = ring->data + (size_t)start * ring->channels;
    if (toRing) {
        memcpy(slot, buf, first * frameBytes);
        memcpy(ring->data, buf + (size_t)first * ring->channels, (frameCount - first) * frameBytes);
    } else {
        memcpy(buf, slot, first * frameBytes);
        memcpy(buf + (size_t)first * ring->channels, ring->data, (frameCount - first) * frameBytes);
    }
}

/* Frames the consumer may still read. */
static uint32_t held(ka_ring* ring)
{
    uint64_t w = KA_LOAD(&ring->writePos, RELAXED);
    uint64_t r = KA_LOAD(&ring->readPos, ACQUIRE);
    /* Frames before flushPos are dropped: no read can reach them any more (see ka_ring_flush). */
    uint64_t f = KA_LOAD(&ring->flushPos, RELAXED);
    if (f > r) r = f;
    return (uint32_t)(w - r);
}

uint32_t ka_ring_writable(ka_ring* ring)
{
    return ring->capacity - held(ring);
}

uint32_t ka_ring_write(ka_ring* ring, const float* frames, uint32_t frameCount)
{
    uint32_t n = ka_ring_writable(ring);
    if (n > frameCount) n = frameCount;
    if (n == 0) return 0;
    uint64_t w = KA_LOAD(&ring->writePos, RELAXED);
    copy_frames(ring, w, (float*)frames, n, 1);
    KA_STORE(&ring->writePos, w + n, RELEASE);
    return n;
}

uint32_t ka_ring_flush(ka_ring* ring, const float* frames, uint32_t frameCount)
{
    uint64_t w = KA_LOAD(&ring->writePos, RELAXED);
    uint32_t n = ring->slots - held(ring); /* the slots no read can reach yet or any more */
    if (n > ring->capacity) n = ring->capacity;
    if (n > frameCount) n = frameCount;
    if (n > 0) {
        copy_frames(ring, w, (float*)frames, n, 1);
        /* Before the flush, so a read that sees the flush sees them too. A read in between finds
         * them behind the frames about to be dropped, which is still in order. */
        KA_STORE(&ring->writePos, w + n, RELEASE);
    }
    /* Sequentially consistent store/load pair with the consumer's `reading` store/flushPos load:
     * either the consumer's read sees this flush, or this sees that read in progress and waits for
     * it to end. Afterwards no read can touch a slot before flushPos, so writable() may hand them out. */
    atomic_store(&ring->flushPos, w);
    while (atomic_load(&ring->reading)) { /* one memcpy at most */ }
    return n;
}

void ka_ring_discard(ka_ring* ring)
{
    uint64_t w = KA_LOAD(&ring->writePos, RELAXED);
    KA_STORE(&ring->flushPos, w, RELEASE);
    KA_STORE(&ring->readPos, w, RELEASE);
}

uint32_t ka_ring_read(ka_ring* ring, float* dst, uint32_t frameCount)
{
    atomic_store(&ring->reading, 1);
    uint64_t r = KA_LOAD(&ring->readPos, RELAXED);
    uint64_t f = atomic_load(&ring->flushPos);
    if (f > r) {
        /* The producer published flushPos after writing every frame before it, so f <= writePos. */
        r = f;
        KA_STORE(&ring->readPos, r, RELEASE);
    }
    uint64_t w = KA_LOAD(&ring->writePos, ACQUIRE);
    uint32_t n = (uint32_t)(w - r);
    if (n > frameCount) n = frameCount;
    if (n > 0) {
        copy_frames(ring, r, dst, n, 0);
        KA_STORE(&ring->readPos, r + n, RELEASE);
    }
    KA_STORE(&ring->reading, 0, RELEASE);
    return n;
}

uint64_t ka_ring_next_position(ka_ring* ring)
{
    uint64_t r = KA_LOAD(&ring->readPos, RELAXED);
    uint64_t f = KA_LOAD(&ring->flushPos, ACQUIRE);
    return f > r ? f : r;
}

uint32_t ka_ring_readable(ka_ring* ring)
{
    uint64_t next = ka_ring_next_position(ring); /* first: the write position is never before it then */
    return (uint32_t)(KA_LOAD(&ring->writePos, ACQUIRE) - next);
}

uint64_t ka_ring_read_position(ka_ring* ring)
{
    return KA_LOAD(&ring->readPos, ACQUIRE);
}

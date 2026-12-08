/* Lock-free single-producer/single-consumer ring of interleaved f32 frames.
 *
 * One thread (the producer) calls ka_ring_write, ka_ring_request_flush and ka_ring_writable;
 * one other thread (the consumer, in the product the audio callback) calls ka_ring_read.
 * Positions are 64-bit frame counters that only grow, so a full ring and an empty ring are
 * never confused and wrap-around is plain modulo arithmetic.
 *
 * Flush is requested by the producer and carried out by the consumer at its next read: it drops
 * exactly the frames written before the request, never frames written after it. That keeps every
 * position single-writer, so the ring stays SPSC-safe while a seek flushes it. */
#ifndef KA_RING_H
#define KA_RING_H

#include <stdatomic.h>
#include <stdint.h>

typedef struct ka_ring {
    float* data;
    uint32_t channels;
    uint32_t capacity;           /* in frames */
    _Atomic uint64_t writePos;  /* written by the producer only */
    _Atomic uint64_t readPos;    /* written by the consumer only (or the producer when no consumer runs) */
    _Atomic uint64_t flushPos;  /* written by the producer only: drop everything before this */
} ka_ring;

/* Returns 0 on success, nonzero when out of memory or the arguments are invalid. */
int ka_ring_init(ka_ring* ring, uint32_t channels, uint32_t capacityFrames);
void ka_ring_uninit(ka_ring* ring);

/* Producer. Copies up to frameCount frames; returns how many fitted. Never blocks. */
uint32_t ka_ring_write(ka_ring* ring, const float* frames, uint32_t frameCount);
/* Producer. Frames that can be written now. */
uint32_t ka_ring_writable(ka_ring* ring);
/* Producer. Drops every frame written so far, at the consumer's next read. */
void ka_ring_request_flush(ka_ring* ring);
/* Producer, only while no consumer runs (device stopped): drops every buffered frame now. */
void ka_ring_discard(ka_ring* ring);

/* Consumer. Copies up to frameCount frames into dst; returns how many were available. */
uint32_t ka_ring_read(ka_ring* ring, float* dst, uint32_t frameCount);

/* Any thread: frames read or dropped by an applied flush since init. */
uint64_t ka_ring_read_position(ka_ring* ring);

#endif

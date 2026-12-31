/* Lock-free single-producer/single-consumer ring of interleaved f32 frames.
 *
 * One thread (the producer) calls ka_ring_write, ka_ring_flush and ka_ring_writable;
 * one other thread (the consumer, in the product the audio callback) calls ka_ring_read.
 * Positions are 64-bit frame counters that only grow, so a full ring and an empty ring are
 * never confused and wrap-around is plain modulo arithmetic.
 *
 * Flush is requested by the producer and carried out by the consumer at its next read: it drops
 * exactly the frames written before the request, never frames written after it. That keeps every
 * position single-writer, so the ring stays SPSC-safe while a seek flushes it.
 *
 * A flush can bring the first frames to play instead. They become visible together with the flush,
 * so a read never falls between the two and finds the ring empty, however long the producer is held
 * up. A full ring takes them too: it has spare slots that ka_ring_write never uses.
 *
 * What the consumer sees of such a flush: a read that comes during it can still give the old frames up
 * to the last one and, in the same read, go straight on with the new ones. Nothing is torn, repeated or
 * out of order, and it happens at most once per flush, but where the two meet a listener would hear a
 * click. So a deck that is being read is flushed only once the output is silent.
 *
 * The space of the dropped frames is free for the producer as soon as the flush is requested, so
 * a seek can go on to refill the whole ring before the consumer's next read. To make that safe the
 * consumer raises `reading` around each read, and the flush request waits (briefly: one memcpy at
 * most) for a read that started before the request to finish. Any later read sees the flush first,
 * so it never touches the slots the producer is now refilling. The consumer never waits.
 *
 * The producer can change the length while the consumer reads. The frames move to new memory, where
 * each keeps its position, so a read finds the same ones in either; the old memory is freed once no
 * read that began before is in it, which takes the same short wait. */
#ifndef KA_RING_H
#define KA_RING_H

#include <stdatomic.h>
#include <stdint.h>

typedef struct ka_ring_memory {
    uint32_t slots;              /* in frames */
    float data[];
} ka_ring_memory;

typedef struct ka_ring {
    _Atomic(ka_ring_memory*) memory; /* replaced by the producer only */
    uint32_t channels;
    uint32_t capacity;           /* the producer's, in frames: what ka_ring_write can fill */
    uint32_t spare;              /* in frames: the slots beside that */
    _Atomic uint64_t writePos;  /* written by the producer only */
    _Atomic uint64_t readPos;    /* written by the consumer only (or the producer when no consumer runs) */
    _Atomic uint64_t flushPos;  /* written by the producer only: drop everything before this */
    _Atomic int reading;         /* written by the consumer only: nonzero while it copies frames out */
} ka_ring;

/* spareFrames is what a flush can bring to a full ring. Returns 0 on success, nonzero when out of
 * memory or the arguments are invalid. */
int ka_ring_init(ka_ring* ring, uint32_t channels, uint32_t capacityFrames, uint32_t spareFrames);
void ka_ring_uninit(ka_ring* ring);

/* Producer. Copies up to frameCount frames; returns how many fitted. Never blocks. */
uint32_t ka_ring_write(ka_ring* ring, const float* frames, uint32_t frameCount);
/* Producer. Frames that can be written now. */
uint32_t ka_ring_writable(ka_ring* ring);
/* Producer. Drops every frame written so far, at the consumer's next read, which goes on with the
 * given frames (none: NULL and 0). Returns how many of those fitted: the spare frames always do,
 * unless that is more than the capacity. The dropped frames' space is writable when this returns. */
uint32_t ka_ring_flush(ka_ring* ring, const float* frames, uint32_t frameCount);
/* Producer. Changes how many frames ka_ring_write can fill. Returns 1 once that is so. A ring that holds
 * more takes no more from here on, except with a flush, and keeps its memory: 0, call this again later. -1: out of memory,
 * or 0 frames; the ring stays as it was. Allocates, and copies what the ring holds. */
int ka_ring_resize(ka_ring* ring, uint32_t capacityFrames);
/* Producer, only while no consumer runs (device stopped): drops every buffered frame now. */
void ka_ring_discard(ka_ring* ring);

/* Consumer. Copies up to frameCount frames into dst; returns how many were available. */
uint32_t ka_ring_read(ka_ring* ring, float* dst, uint32_t frameCount);

/* Consumer: the position of the next frame a read gives, past what a flush asked for has dropped. */
uint64_t ka_ring_next_position(ka_ring* ring);
/* Consumer: how many frames a read would find now. */
uint32_t ka_ring_readable(ka_ring* ring);

/* Any thread: frames read or dropped by an applied flush since init. */
uint64_t ka_ring_read_position(ka_ring* ring);

#endif

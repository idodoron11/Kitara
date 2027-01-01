/* A deck: the stream of one file on its way to the audio callback. The output has two, so the next
 * file can wait in one while the other plays.
 *
 * It is a ring and where its stream ends. The end is a position, not a flag: the consumer is past the
 * end only when it has read up to exactly there, so an end can be taken back (a seek brings other
 * frames) without the consumer ever mixing up the two. The threads are those of the ring. */
#ifndef KA_DECK_H
#define KA_DECK_H

#include "ka_ring.h"

typedef struct ka_deck {
    ka_ring ring;
    _Atomic uint64_t end;    /* written by the producer: the position after the last frame, once that is written */
    _Atomic int expectsData; /* written by the producer: running dry now is an underrun */
    _Atomic uint64_t start;  /* written by the producer: the position of the first frame of the stream, before the flush that brings it */
    _Atomic int breaksOff;   /* written by the producer: the stream has no more frames, but no end either */
    uint32_t fallFrames;     /* the consumer's: over how many frames such a stream falls silent; 0 while it is none */
    uint64_t heardStart;     /* the consumer's: the start of the stream it has read from last */
} ka_deck;

/* As ka_ring_init. */
int ka_deck_init(ka_deck* deck, uint32_t channels, uint32_t capacityFrames, uint32_t spareFrames);
void ka_deck_uninit(ka_deck* deck);

/* Producer: as ka_ring_write and ka_ring_flush (with no consumer running, the old frames go at once).
 * Frames that follow the end of a stream take that back. A flush begins another stream: another file, or
 * another place in the same one. */
uint32_t ka_deck_write(ka_deck* deck, const float* frames, uint32_t frameCount);
uint32_t ka_deck_flush(ka_deck* deck, const float* frames, uint32_t frameCount, int consumerRuns);
/* Producer: as ka_ring_resize. */
int ka_deck_resize(ka_deck* deck, uint32_t capacityFrames);
/* Producer: nothing follows what is written. Complete: another deck may go on after it. */
void ka_deck_end(ka_deck* deck, int complete);

/* Consumer, after a read that came short: every frame of the complete stream has been read. */
int ka_deck_is_over(ka_deck* deck);
/* Consumer: how many frames are still to be read, also of a stream that broke off; UINT64_MAX while more may follow. */
uint64_t ka_deck_left(ka_deck* deck);
/* Consumer: how many of frameCount frames can play now, frames of silence included where nothing
 * follows any more. 0 while the next ones are only late. */
uint32_t ka_deck_ready(ka_deck* deck, uint32_t frameCount);
/* Consumer: reads frameCount frames, with silence for those there are not. Returns how many there were. */
uint32_t ka_deck_read_ready(ka_deck* deck, float* dst, uint32_t frameCount);
/* The same, but goes on at the level of the last frame, which it keeps in `last`: for a stream that breaks off while its gain falls. */
uint32_t ka_deck_read_held(ka_deck* deck, float* dst, uint32_t frameCount, float* last);
/* Consumer, after a read of `got` frames: when the stream breaks off, its last rampFrames fall to silence in a
 * straight line, or all that are left if that is noticed later. Returns the level of the last of the frames. */
float ka_deck_fall_silent(ka_deck* deck, float* frames, uint32_t got, uint32_t rampFrames);
/* Consumer, after a read of `got` frames: whether it is the first to reach another stream. *first
 * receives how many of the frames still belong to the one before. */
int ka_deck_has_new_stream(ka_deck* deck, uint32_t got, uint32_t* first);
/* Consumer: the stream that waits here goes on with one from the other deck, and so is not a new one. */
void ka_deck_goes_on(ka_deck* deck);
/* Any thread. */
int ka_deck_expects_data(ka_deck* deck);

#endif

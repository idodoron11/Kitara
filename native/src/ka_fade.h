/* The fade on everything the output plays: down before a pause, a stop or another file, and up again.
 *
 * The control thread asks; the request reaches the audio callback as one complete value (see
 * ka_gain.h) and always goes on from the level reached, so a fade can be turned around or cut short
 * at any moment without a jump. A fade that has reached silence holds: no more frames may play until
 * the next fade in, so what follows is not lost and playback resumes at the frame it stopped at. */
#ifndef KA_FADE_H
#define KA_FADE_H

#include <stdatomic.h>
#include <stdint.h>

typedef enum { KA_FADE_NONE, KA_FADE_IN, KA_FADE_OUT, KA_FADE_HELD } ka_fade_phase;

typedef struct ka_fade {
    _Atomic uint64_t request;   /* written by the control thread: a serial number, the direction and the length */
    _Atomic uint64_t heldFor;   /* written by the consumer: the request whose fade out has ended */
    /* The consumer's only (or the control thread's, while no consumer runs): */
    uint64_t taken;             /* the request being carried out */
    ka_fade_phase phase;
    float level;                /* the gain of the last frame */
    float from;                 /* the level that a fade out started at */
    uint32_t length;            /* of the fade, in frames */
    uint32_t done;              /* frames of it so far */
    uint32_t rampFrames;        /* the shortest fade */
} ka_fade;

/* Only while no consumer runs: full level, no fade. */
void ka_fade_init(ka_fade* fade, uint32_t rampFrames);

/* Only while no consumer runs: the output goes on at another rate. A fade under way, or a hold, goes on from
 * where it is and ends at the same time. */
void ka_fade_change_rate(ka_fade* fade, uint32_t rampFrames, uint32_t from, uint32_t to);

/* Control thread. Down to silence in `frames`, then hold: gain = 1 - ln(p) / ln(100), p being the
 * per cent of the time gone by, from 1 to 100. As short as the ramp (0 too), it is a straight line. A
 * fade out under way never takes longer because of another one, only shorter. */
void ka_fade_out(ka_fade* fade, uint32_t frames, int consumerRuns);

/* Control thread. Up to full level in a straight line that takes `frames` from silence, or less from
 * the level reached. 0: full level at once, for the start of a file. When no consumer runs, nothing
 * sounds, so it starts from silence. */
void ka_fade_in(ka_fade* fade, uint32_t frames, int consumerRuns);

/* Control thread, or any that does not mind an answer about the previous request: whether the fade
 * out asked for last has reached silence. */
int ka_fade_is_out(ka_fade* fade);

/* Consumer, before reading: how many of frameCount frames may play now. 0 while held. */
uint32_t ka_fade_begin(ka_fade* fade, uint32_t frameCount);
/* Consumer. Fades the next frames in place: at most what ka_fade_begin said. */
void ka_fade_apply(ka_fade* fade, float* frames, uint32_t frameCount, uint32_t channels);

#endif

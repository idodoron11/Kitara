/* A gain that glides: any thread sets where it goes, the audio callback applies it in place.
 *
 * The pattern for everything the callback does to the sound: a setting reaches it as one complete
 * value swapped in atomically, a change ramps so it does not click, and everything else belongs to
 * the callback alone. A gain of 1 leaves the samples exactly as they are. */
#ifndef KA_GAIN_H
#define KA_GAIN_H

#include <stdatomic.h>
#include <stdint.h>

typedef struct ka_gain {
    _Atomic float target;   /* written by any thread */
    /* The consumer's only (or the starting thread's, while no consumer runs): */
    uint32_t rampFrames;    /* how long a change takes */
    uint32_t rampLeft;      /* frames until the goal is reached */
    float goal;             /* the target the ramp goes to */
    float step;             /* per frame */
    float current;          /* the gain of the last frame */
} ka_gain;

void ka_gain_init(ka_gain* gain, float value);

/* Any thread. Clamps to 0..1; not a number is 0. */
void ka_gain_set(ka_gain* gain, float value);

/* Only while no consumer runs: puts the gain at its target at once, with ramps of rampFrames from now on. */
void ka_gain_settle(ka_gain* gain, uint32_t rampFrames);

/* Consumer. Multiplies frameCount interleaved frames by the gain. */
void ka_gain_apply(ka_gain* gain, float* frames, uint32_t frameCount, uint32_t channels);

#endif

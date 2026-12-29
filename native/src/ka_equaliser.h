/* The equaliser of one deck: a gain (the pre-amplifier) and then one peaking filter for each band, on
 * the frames of that deck before the two are mixed. A host sets a whole curve; the audio callback
 * applies it in place, in double precision.
 *
 * A curve reaches the callback whole: the control side fills a spare one and swaps it in with one atomic
 * exchange, and neither side ever waits for the other. A change glides over a few milliseconds from
 * wherever the sound is, also from an unfinished glide. While the curve is neutral (off, or every gain 0)
 * and no glide runs, the samples are not touched.
 *
 * The filters remember the last frames, so they ring on. That memory belongs to the stream: a new one
 * starts without any (restart), and one that goes on in the other deck takes it along (follow). */
#ifndef KA_EQUALISER_H
#define KA_EQUALISER_H

#include <stdatomic.h>
#include <stdint.h>

#define KA_EQUALISER_CHANNELS 8
#define KA_EQUALISER_BANDS 15 /* the most a curve has */
#define KA_EQUALISER_BANKS 2  /* the filters of the 10 bands and those of the 15 */

/* A second-order filter: y = b0 x + b1 x1 + b2 x2 - a1 y1 - a2 y2. */
typedef struct ka_section { double b0, b1, b2, a1, a2; } ka_section;

/* A curve as the callback uses it. Every bank is always there: the glide from 10 bands to 15 runs both. */
typedef struct ka_curve {
    double gain;
    double wet[KA_EQUALISER_BANKS]; /* 1: the bank is in use. 0: it is passed by, and its filters are flat */
    ka_section sections[KA_EQUALISER_BANKS][KA_EQUALISER_BANDS];
} ka_curve;

typedef struct ka_equaliser {
    /* Shared: three curves, of which the callback has one, the control side has one, and the third is in `latest`. */
    ka_curve curves[3];
    _Atomic uint32_t latest;  /* its number, and a flag while the callback has not taken it */
    /* The control side's: */
    uint32_t spare;
    uint32_t sampleRate;      /* 0 while closed */
    double preAmp;
    uint32_t bands;           /* 0: off */
    double gains[KA_EQUALISER_BANDS];
    /* The callback's: */
    uint32_t goal;            /* the number of the curve that is heard, once no glide runs */
    ka_curve from;            /* where the glide began */
    uint32_t rampFrames;
    uint32_t rampLeft;        /* frames until the goal is reached */
    /* The last two samples at each point of a bank: before its first filter, and after each one. */
    double history[KA_EQUALISER_CHANNELS][KA_EQUALISER_BANKS][KA_EQUALISER_BANDS + 1][2];
} ka_equaliser;

/* Control side, one thread at a time. */
void ka_equaliser_init(ka_equaliser* eq); /* off */
/* Only while no callback runs: the curve set last, for this rate. */
void ka_equaliser_open(ka_equaliser* eq, uint32_t sampleRate, uint32_t rampFrames);
void ka_equaliser_close(ka_equaliser* eq);
/* In dB. 10 or 15 bands, or 0 for off. Returns 0, or nonzero when it is another number or a value is not finite. */
int ka_equaliser_set(ka_equaliser* eq, double preAmp, const double* gains, uint32_t bands);

/* The callback, or the starting thread while none runs: the curve set last holds at once. */
void ka_equaliser_settle(ka_equaliser* eq);

/* The callback: */
/* A new stream begins: nothing rings, and the curve set last holds from its first frame. */
void ka_equaliser_restart(ka_equaliser* eq);
/* The stream that `old` was applied to goes on here: with what rings there, gliding to this one's own curve. */
void ka_equaliser_follow(ka_equaliser* eq, const ka_equaliser* old);
/* Nothing rings any more. */
void ka_equaliser_silence(ka_equaliser* eq);
/* Applies the curve to interleaved frames. Returns 0 if it left them all as they were. */
int ka_equaliser_apply(ka_equaliser* eq, float* frames, uint32_t frameCount, uint32_t channels);

#endif

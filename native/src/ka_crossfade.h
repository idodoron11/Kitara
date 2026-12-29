/* The gains of two decks that are heard together: the old one's falls in a straight line to 0 over
 * the crossfade, the new one's rises in a straight line to 1 over its fade in. Whenever the two add
 * up to more than 1, both are divided by their sum, so the mix never exceeds what either deck may.
 *
 * All of it belongs to the audio callback. */
#ifndef KA_CROSSFADE_H
#define KA_CROSSFADE_H

#include <stdint.h>

typedef struct ka_crossfade {
    float from;          /* the old deck's gain at frame 0 of its fall */
    uint32_t fall;       /* how many frames it takes to silence */
    uint32_t fallen;     /* of those, how many have played */
    uint32_t rise;       /* the same for the new deck, up to full level */
    uint32_t risen;
    uint32_t rampFrames; /* the shortest of either */
} ka_crossfade;

/* Only while no consumer runs. */
void ka_crossfade_init(ka_crossfade* fade, uint32_t rampFrames);

/* Only while no consumer runs: both decks go on at another rate, from the gains they have reached. */
void ka_crossfade_change_rate(ka_crossfade* fade, uint32_t rampFrames, uint32_t from, uint32_t to);

/* The deck that played until now begins to fall and the other to rise, from silence. When the one that
 * played is itself still rising, it falls from the gain it has reached. Neither takes less than the ramp. */
void ka_crossfade_begin(ka_crossfade* fade, uint32_t fall, uint32_t rise, int stillRises);

/* The old deck has only this many frames left: it falls faster if it would not be silent by then. */
void ka_crossfade_ends_in(ka_crossfade* fade, uint64_t frames);

/* Frames until the old deck is silent. */
uint32_t ka_crossfade_left(const ka_crossfade* fade);
int ka_crossfade_has_risen(const ka_crossfade* fade);

/* Mixes frameCount frames of the old deck, at most those that are left, into those of the new one. */
void ka_crossfade_mix(ka_crossfade* fade, float* frames, const float* old, uint32_t frameCount, uint32_t channels);
/* Goes on with the rise alone, once the old deck is silent. */
void ka_crossfade_rise(ka_crossfade* fade, float* frames, uint32_t frameCount, uint32_t channels);

#endif

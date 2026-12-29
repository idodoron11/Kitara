#include "ka_crossfade.h"

void ka_crossfade_init(ka_crossfade* fade, uint32_t rampFrames)
{
    fade->from = 0.0f;
    fade->fall = fade->fallen = fade->rise = fade->risen = 0;
    fade->rampFrames = rampFrames ? rampFrames : 1;
}

static uint32_t at_least(uint32_t frames, uint32_t least)
{
    return frames < least ? least : frames;
}

static float falling(const ka_crossfade* fade)
{
    return fade->from * (1.0f - (float)fade->fallen / (float)fade->fall);
}

static float rising(const ka_crossfade* fade)
{
    return ka_crossfade_has_risen(fade) ? 1.0f : (float)fade->risen / (float)fade->rise;
}

void ka_crossfade_begin(ka_crossfade* fade, uint32_t fall, uint32_t rise, int stillRises)
{
    fade->from = stillRises ? rising(fade) : 1.0f;
    fade->fall = at_least(fall, fade->rampFrames);
    fade->rise = at_least(rise, fade->rampFrames);
    fade->fallen = fade->risen = 0;
}

void ka_crossfade_ends_in(ka_crossfade* fade, uint64_t frames)
{
    uint32_t left = ka_crossfade_left(fade);
    if (frames >= left) return;
    /* Its frames can be over sooner than a ramp: what the new deck makes up for still glides. */
    uint32_t shortest = left < fade->rampFrames ? left : fade->rampFrames;
    if (frames < shortest) frames = shortest;
    if (frames == left) return;
    fade->from = falling(fade);
    fade->fall = (uint32_t)frames;
    fade->fallen = 0;
}

uint32_t ka_crossfade_left(const ka_crossfade* fade)
{
    return fade->fall - fade->fallen;
}

int ka_crossfade_has_risen(const ka_crossfade* fade)
{
    return fade->risen >= fade->rise;
}

void ka_crossfade_mix(ka_crossfade* fade, float* frames, const float* old, uint32_t frameCount, uint32_t channels)
{
    for (; frameCount > 0; frameCount--) {
        float down = falling(fade), up = rising(fade), sum = down + up;
        if (sum > 1.0f) {
            down /= sum;
            up /= sum;
        }
        for (uint32_t c = 0; c < channels; c++, frames++) *frames = *frames * up + *old++ * down;
        fade->fallen++;
        if (fade->risen < fade->rise) fade->risen++;
    }
}

void ka_crossfade_rise(ka_crossfade* fade, float* frames, uint32_t frameCount, uint32_t channels)
{
    for (; frameCount > 0 && !ka_crossfade_has_risen(fade); frameCount--) {
        float gain = rising(fade);
        for (uint32_t c = 0; c < channels; c++) *frames++ *= gain;
        fade->risen++;
    }
}

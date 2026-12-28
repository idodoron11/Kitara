#include "ka_gain.h"

#include <stddef.h>

static float clamp(float value)
{
    if (!(value > 0.0f)) return 0.0f; /* also not a number */
    return value > 1.0f ? 1.0f : value;
}

void ka_gain_init(ka_gain* gain, float value)
{
    atomic_init(&gain->target, clamp(value));
    ka_gain_settle(gain, 1);
}

void ka_gain_set(ka_gain* gain, float value)
{
    atomic_store_explicit(&gain->target, clamp(value), memory_order_relaxed);
}

void ka_gain_settle(ka_gain* gain, uint32_t rampFrames)
{
    gain->rampFrames = rampFrames ? rampFrames : 1;
    gain->rampLeft = 0;
    gain->step = 0.0f;
    gain->goal = gain->current = atomic_load_explicit(&gain->target, memory_order_relaxed);
}

void ka_gain_apply(ka_gain* gain, float* frames, uint32_t frameCount, uint32_t channels)
{
    float target = atomic_load_explicit(&gain->target, memory_order_relaxed);
    if (target != gain->goal) {
        gain->goal = target;
        gain->rampLeft = gain->rampFrames;
        gain->step = (target - gain->current) / (float)gain->rampFrames;
    }

    for (; frameCount > 0 && gain->rampLeft > 0; frameCount--) {
        gain->rampLeft--;
        gain->current = gain->goal - gain->step * (float)gain->rampLeft; /* the goal itself at the end */
        for (uint32_t c = 0; c < channels; c++) *frames++ *= gain->current;
    }

    if (gain->current == 1.0f) return;
    size_t samples = (size_t)frameCount * channels;
    for (size_t i = 0; i < samples; i++) frames[i] *= gain->current;
}

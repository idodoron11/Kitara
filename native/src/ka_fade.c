#include "ka_fade.h"

#include <math.h>
#include <stddef.h>

#define OUTWARD (1ull << 32) /* the direction's bit; below it the length, above it the serial number */

static uint64_t next_request(ka_fade* fade, uint64_t what)
{
    uint64_t serial = (atomic_load_explicit(&fade->request, memory_order_relaxed) >> 33) + 1;
    return serial << 33 | what;
}

static uint32_t length_of(uint64_t request)
{
    return (uint32_t)request;
}

static void hold(ka_fade* fade)
{
    fade->phase = KA_FADE_HELD;
    fade->level = 0.0f;
    atomic_store_explicit(&fade->heldFor, fade->taken, memory_order_release);
}

/* The level of a fade out once `done` of its frames have played. */
static float level_out(const ka_fade* fade)
{
    float part = (float)fade->done / (float)fade->length;
    if (fade->length <= fade->rampFrames) return fade->from * (1.0f - part);
    float percent = 100.0f * part;
    return percent <= 1.0f ? fade->from : fade->from * (1.0f - logf(percent) / logf(100.0f));
}

void ka_fade_init(ka_fade* fade, uint32_t rampFrames)
{
    atomic_init(&fade->request, 0);
    atomic_init(&fade->heldFor, 0);
    fade->taken = 0;
    fade->phase = KA_FADE_NONE;
    fade->level = fade->from = 1.0f;
    fade->length = fade->done = 0;
    fade->rampFrames = rampFrames ? rampFrames : 1;
}

/* Consumer: goes over to the request, from the level reached. */
static void take(ka_fade* fade, uint64_t request)
{
    uint32_t length = length_of(request);
    fade->taken = request;
    if (request & OUTWARD) {
        if (fade->level == 0.0f) { hold(fade); return; } /* silent already, or held */
        if (fade->phase == KA_FADE_OUT && fade->length - fade->done <= length) return;
        fade->phase = KA_FADE_OUT;
        fade->from = fade->level;
        fade->length = length;
        fade->done = 0;
    } else if (length == 0) {
        fade->phase = KA_FADE_NONE;
        fade->level = 1.0f;
    } else {
        fade->phase = KA_FADE_IN;
        fade->length = length;
        fade->done = (uint32_t)(fade->level * (float)length);
    }
}

void ka_fade_change_rate(ka_fade* fade, uint32_t rampFrames, uint32_t from, uint32_t to)
{
    uint64_t request = atomic_load_explicit(&fade->request, memory_order_relaxed);
    if (request != fade->taken) take(fade, request);
    int isRamp = fade->length <= fade->rampFrames;
    double done = fade->length ? (double)fade->done / fade->length : 0.0;
    fade->rampFrames = rampFrames ? rampFrames : 1;
    if (fade->length) {
        fade->length = isRamp ? fade->rampFrames : (uint32_t)((uint64_t)fade->length * to / from);
        fade->done = (uint32_t)(done * fade->length);
    }

    /* The request says how long it takes, too. It stays the same one: whoever waits for its end still does. */
    uint32_t length = (uint32_t)((uint64_t)length_of(request) * to / from);
    if ((request & OUTWARD) && length < fade->rampFrames) length = fade->rampFrames;
    int isHeld = atomic_load_explicit(&fade->heldFor, memory_order_relaxed) == request;
    fade->taken = (request & ~(uint64_t)UINT32_MAX) | length;
    atomic_store_explicit(&fade->request, fade->taken, memory_order_release);
    if (isHeld) atomic_store_explicit(&fade->heldFor, fade->taken, memory_order_release);
}

void ka_fade_out(ka_fade* fade, uint32_t frames, int consumerRuns)
{
    uint64_t last = atomic_load_explicit(&fade->request, memory_order_relaxed);
    if (frames < fade->rampFrames) frames = fade->rampFrames;
    /* Also when the consumer has not seen the last one yet, which this must not replace then. */
    if ((last & OUTWARD) && length_of(last) <= frames) return;
    uint64_t request = next_request(fade, OUTWARD | frames);
    atomic_store_explicit(&fade->request, request, memory_order_release);
    if (consumerRuns) return;
    fade->taken = request;
    hold(fade);
}

void ka_fade_in(ka_fade* fade, uint32_t frames, int consumerRuns)
{
    uint64_t request = next_request(fade, frames);
    atomic_store_explicit(&fade->request, request, memory_order_release);
    if (consumerRuns) return;
    fade->level = 0.0f;
    take(fade, request);
}

int ka_fade_is_out(ka_fade* fade)
{
    uint64_t request = atomic_load_explicit(&fade->request, memory_order_acquire);
    return (request & OUTWARD) && atomic_load_explicit(&fade->heldFor, memory_order_acquire) == request;
}

uint32_t ka_fade_begin(ka_fade* fade, uint32_t frameCount)
{
    uint64_t request = atomic_load_explicit(&fade->request, memory_order_acquire);
    if (request != fade->taken) take(fade, request);
    if (fade->phase == KA_FADE_HELD) return 0;
    if (fade->phase != KA_FADE_OUT) return frameCount;
    uint32_t left = fade->length - fade->done;
    return frameCount < left ? frameCount : left;
}

void ka_fade_apply(ka_fade* fade, float* frames, uint32_t frameCount, uint32_t channels)
{
    for (; frameCount > 0 && fade->phase != KA_FADE_NONE; frameCount--) {
        fade->done++;
        int over = fade->done >= fade->length;
        if (fade->phase == KA_FADE_OUT) fade->level = over ? 0.0f : level_out(fade);
        else fade->level = over ? 1.0f : (float)fade->done / (float)fade->length;
        for (uint32_t c = 0; c < channels; c++) *frames++ *= fade->level;
        if (!over) continue;
        if (fade->phase == KA_FADE_OUT) { hold(fade); return; }
        fade->phase = KA_FADE_NONE;
    }
}

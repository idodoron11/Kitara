#include "ka_output.h"
#include "ka_cards.h"
#include "ka_convert.h"
#include "ka_crossfade.h"
#include "ka_deck.h"
#include "ka_equaliser.h"
#include "ka_fade.h"
#include "ka_gain.h"

#include "miniaudio.h"

#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define CAPTURE_DEFAULT_RATE 48000u
#define RAMPS_PER_SECOND 200u /* a change of gain takes 5 ms: too short to hear, too long to click */
#define SPARES_PER_SECOND 10u /* a flush brings up to 100 ms to a full deck */
#define DECKS 2
#define MAX_CHANNELS 8
#define MIX_FRAMES 256u /* two decks are mixed this many frames at a time */
/* In the route, beside the playing deck's number: */
#define JOINS 2u    /* the other deck follows it by itself */
#define OVERLAPS 4u /* the other deck, which it followed, is still heard */
#define RISES 8u    /* it still fades in */
#define CUTS 16u    /* only with OVERLAPS: the old deck has to be silent at once */
/* Beside the events of the API: a device has gone, maybe the open one. */
#define EVENT_ONE_LEFT (1u << 16)
/* How long an error waits for the news that the device has gone, which can come after it. */
#define LOSS_KNOWN_WITHIN_MS 500

struct ka_output {
    int backend;
    ma_context context;
    int contextReady;
    ma_context cards;                /* ALSA, for exclusive mode beside a sound server; opened when it is first needed */
    int cardsReady;
    ma_device device;
    int deviceOpen;
    int followsDefault;              /* the device was opened as the system's default one */
    ma_device_id defaultId;          /* that one, by the time it was opened */
    ka_device_watch* deviceWatch;
    ka_deck decks[DECKS];
    int decksReady;
    /* The playing deck and the flags above, in one value, so the end of a deck and a host that changes
     * its mind at the same moment never both have their way. The callback goes to the other deck only
     * while JOINS is set, and else only clears the other flags. */
    _Atomic uint32_t route;
    _Atomic int reading;             /* written by the consumer only: nonzero while it follows the route */
    /* How the other deck follows, written by the control thread while JOINS is not set and no read runs. */
    uint64_t overlapStart;           /* the playing deck's position where both begin to be heard */
    uint32_t overlapFrames;          /* 0: it follows at the end */
    uint32_t riseFrames;
    ka_crossfade crossfade;          /* the consumer's, like the buffer for it */
    float old[MIX_FRAMES * MAX_CHANNELS];
    float last[MAX_CHANNELS];        /* the consumer's: the last frame of the deck that is or becomes the old one; silence once nothing sounds */
    ka_equaliser equalisers[DECKS];  /* one for each deck, on its frames before the mix; the settings outlive close and open */
    int equalised;                   /* the consumer's: one of them has changed frames of this render */
    ma_mutex equaliserLock;          /* between the threads that set a curve and the one that opens; never the consumer's */
    ka_gain volume;                  /* on the finished mix; outlives close and open */
    ka_fade fade;                    /* on the finished mix, whatever the volume is */
    ka_fade cut;                     /* on top of that, for a change of device: the fade before it knows nothing of it */
    int isSilenced;                  /* the control thread's: the cut was asked for */
    _Atomic uint32_t heldFrames;     /* silent ones the device has taken since a hold began */
    uint32_t channels;
    uint32_t sampleRate;
    uint32_t closedChannels;         /* what these were before it closed: a reopen goes on from there */
    uint32_t closedSampleRate;
    int isExclusive;                 /* the open consumer takes s32, and nobody else has the device */
    int isLow24;                     /* and that as 24 bits at the low end of 32 */
    _Atomic uint64_t framesConsumed;
    _Atomic uint64_t underrunFrames; /* silence played while frames were expected */
    _Atomic int captureRunning;   /* capture: the consumer may read */
    _Atomic int draining;         /* and is reading */
    _Atomic int deviceRunning;    /* device/null: started and not yet stopped or lost */
    _Atomic int failed;           /* the open device was reported lost or failed: it takes no frames any more */
    _Atomic uint32_t ticks;       /* how often the device has asked for frames */
    ma_mutex watchedLock;         /* between the thread that opens and the one that waits for events */
    ma_device_id watchedId;       /* the open device, where its loss is noticed here */
    int isWatched;
    _Atomic int stopRequested;    /* the host asked for the stop that miniaudio reports next */
    _Atomic uint32_t events;
    ma_event eventSignal;
    ma_mutex messageLock;
    char message[256];
};

/* ---------------------------------------------------------------- notifications */

static void write_message(ka_output* o, const char* message)
{
    ma_mutex_lock(&o->messageLock);
    snprintf(o->message, sizeof o->message, "%s", message);
    ma_mutex_unlock(&o->messageLock);
}

static void post_events(ka_output* o, uint32_t events, const char* message)
{
    if (message) write_message(o, message);
    if (events & (KA_EVENT_DEVICE_LOST | KA_EVENT_ERROR)) atomic_store(&o->failed, 1);
    atomic_fetch_or(&o->events, events);
    ma_event_signal(&o->eventSignal);
}

/* miniaudio notifications run on a backend thread (sometimes the audio thread). They only set
 * bits and signal an event: the host's waiting thread does the rest. */
static void on_notification(const ma_device_notification* n)
{
    ka_output* o = (ka_output*)n->pDevice->pUserData;
    if (n->type == ma_device_notification_type_stopped) {
        int wasRunning = atomic_exchange(&o->deviceRunning, 0);
        if (wasRunning && !atomic_load(&o->stopRequested))
            post_events(o, KA_EVENT_DEVICE_LOST, "The output device stopped unexpectedly.");
    } else if (n->type == ma_device_notification_type_rerouted) {
        /* Core Audio says so too when the stream then did not start on the other device. */
        if (atomic_load(&o->deviceRunning) && ma_device_get_state(n->pDevice) == ma_device_state_stopped && atomic_exchange(&o->deviceRunning, 0)) {
            post_events(o, KA_EVENT_DEVICE_LOST, "The output did not start on the new default device.");
            return;
        }
        post_events(o, KA_EVENT_DEFAULT_CHANGED, NULL); /* Core Audio and PulseAudio: the stream is on another device already */
    }
}

/* The same news where Kitara keeps miniaudio from moving the stream, on a thread of the system's. */
static void on_default_changed(void* user)
{
    post_events((ka_output*)user, KA_EVENT_DEFAULT_CHANGED, NULL);
}

/* Likewise. It can be any device, and to find out takes a lock and a while, so that is left to who waits for events. */
static void on_one_left(void* user)
{
    post_events((ka_output*)user, EVENT_ONE_LEFT, NULL);
}

void ka_output_watch_for(ka_output* o, const ma_device_id* id)
{
    ma_mutex_lock(&o->watchedLock);
    int isWatched = o->deviceWatch && id;
    o->isWatched = isWatched;
    if (isWatched) o->watchedId = *id;
    ma_mutex_unlock(&o->watchedLock);
    if (isWatched) on_one_left(o); /* it can have gone just before */
}

void ka_output_watch_devices(ka_output* o, ma_backend backend)
{
    o->deviceWatch = ka_device_watch_start(backend, on_default_changed, on_one_left, o);
}

/* Under the lock, so that what is found is never taken for the next device. */
static int find_loss(ka_output* o)
{
    ma_mutex_lock(&o->watchedLock);
    int isLost = o->isWatched && ka_device_watch_is_gone(o->deviceWatch, &o->watchedId);
    if (isLost) {
        o->isWatched = 0; /* it is lost once */
        atomic_store(&o->failed, 1);
        write_message(o, "The output device has gone.");
    }
    ma_mutex_unlock(&o->watchedLock);
    return isLost;
}

/* What the host is told: whether the open device was lost, and only if it wasn't, that it failed. */
static uint32_t settle_events(ka_output* o, uint32_t pending)
{
    if (pending & (EVENT_ONE_LEFT | KA_EVENT_ERROR)) {
        int isLost = find_loss(o);
        for (int ms = 0; !isLost && (pending & KA_EVENT_ERROR) && o->deviceWatch && ms < LOSS_KNOWN_WITHIN_MS; ms += 20) {
            if (!atomic_load(&o->failed) || (atomic_load(&o->events) & KA_EVENT_WAKE)) break;
            ka_device_watch_wait(20);
            isLost = find_loss(o);
        }
        if (isLost) pending = (pending & ~(uint32_t)KA_EVENT_ERROR) | KA_EVENT_DEVICE_LOST;
    }
    return pending & ~EVENT_ONE_LEFT;
}

static void on_log(void* user, ma_uint32 level, const char* message)
{
    ka_output* o = (ka_output*)user;
    if (level == MA_LOG_LEVEL_ERROR && atomic_load(&o->deviceRunning))
        post_events(o, KA_EVENT_ERROR, message);
}

/* ---------------------------------------------------------------- the audio callback */

/* Frames of a deck that is heard are still to come. */
static int expects_data(ka_output* o)
{
    uint32_t route = atomic_load(&o->route);
    return ka_deck_expects_data(&o->decks[route & 1]) || ((route & OVERLAPS) && ka_deck_expects_data(&o->decks[!(route & 1)]));
}

/* Goes to the other deck, unless the host has just taken that back: its answer counts from the next read. */
static int follow(ka_output* o, uint32_t route, uint32_t flags)
{
    return atomic_compare_exchange_strong(&o->route, &route, !(route & 1) | flags);
}

/* Applies the deck's own equaliser to the frames just read from it: got of them, and then others up to
 * frameCount that stand in for missing ones. A stream that begins among them starts with nothing that rings. */
static void equalise(ka_output* o, uint32_t deck, float* frames, uint32_t got, uint32_t frameCount)
{
    ka_equaliser* eq = &o->equalisers[deck];
    uint32_t first;
    if (ka_deck_has_new_stream(&o->decks[deck], got, &first)) {
        o->equalised |= ka_equaliser_apply(eq, frames, first, o->channels);
        ka_equaliser_restart(eq);
        frames += (size_t)first * o->channels;
        frameCount -= first;
    }
    o->equalised |= ka_equaliser_apply(eq, frames, frameCount, o->channels);
}

/* Nothing sounds any more: nothing is left that could end in a click or ring on. */
static void fall_silent(ka_output* o)
{
    memset(o->last, 0, sizeof o->last);
    for (int i = 0; i < DECKS; i++) ka_equaliser_silence(&o->equalisers[i]);
}

/* The next frames of the playing deck, up to where the other one begins to overlap it. *goesOn: that
 * one now plays, so there may be more. */
static uint32_t read_one(ka_output* o, uint32_t route, float* dst, uint32_t frameCount, int* goesOn)
{
    ka_deck* deck = &o->decks[route & 1];
    int joins = (route & JOINS) != 0, overlaps = joins && o->overlapFrames > 0;
    uint64_t late = 0; /* how far the deck is past the start of the overlap */
    uint32_t most = frameCount;
    if (overlaps) {
        uint64_t next = ka_ring_next_position(&deck->ring);
        if (next >= o->overlapStart) { most = 0; late = next - o->overlapStart; }
        else if (o->overlapStart - next < most) most = (uint32_t)(o->overlapStart - next);
    }
    uint32_t got = most ? ka_ring_read(&deck->ring, dst, most) : 0;
    if (got) memcpy(o->last, dst + (size_t)(got - 1) * o->channels, o->channels * sizeof(float));
    equalise(o, route & 1, dst, got, got);
    /* Where an overlap begins before a stream breaks off, that fades it out. */
    if (!overlaps || ka_ring_next_position(&deck->ring) + ka_ring_readable(&deck->ring) <= o->overlapStart) {
        float level = ka_deck_fall_silent(deck, dst, got, o->sampleRate / RAMPS_PER_SECOND);
        for (uint32_t c = 0; c < o->channels; c++) o->last[c] *= level;
    }
    if (route & RISES) {
        ka_crossfade_rise(&o->crossfade, dst, got, o->channels);
        if (ka_crossfade_has_risen(&o->crossfade)) {
            atomic_fetch_and(&o->route, ~RISES);
            route &= ~RISES;
        }
    }
    if (got == frameCount || !joins) return got;
    if (ka_deck_is_over(deck)) {
        *goesOn = follow(o, route, 0); /* also before the overlap was due: nothing is left to fade */
        if (*goesOn) { /* one piece of sound for the filters too */
            uint32_t next = !(route & 1);
            ka_deck_goes_on(&o->decks[next]);
            ka_equaliser_follow(&o->equalisers[next], &o->equalisers[route & 1]);
        }
    } else if (overlaps && got == most) {
        uint32_t left = late < o->overlapFrames ? o->overlapFrames - (uint32_t)late : 0;
        *goesOn = follow(o, route, OVERLAPS | RISES);
        if (*goesOn) ka_crossfade_begin(&o->crossfade, left, o->riseFrames, (route & RISES) != 0);
    }
    return got;
}

/* The next frames of both decks, mixed, until the old one is silent. They keep in step: when the
 * frames of one are late, both wait; but a cut doesn't wait for the old one, which may never go on.
 * *goesOn: the playing one is alone now. */
static uint32_t read_both(ka_output* o, uint32_t route, float* dst, uint32_t frameCount, int* goesOn)
{
    ka_deck* deck = &o->decks[route & 1];
    ka_deck* old = &o->decks[!(route & 1)];
    uint32_t got = 0;
    if (route & CUTS) ka_crossfade_ends_in(&o->crossfade, 0);
    while (got < frameCount) {
        ka_crossfade_ends_in(&o->crossfade, ka_deck_left(old));
        uint32_t n = ka_crossfade_left(&o->crossfade);
        if (n > MIX_FRAMES) n = MIX_FRAMES;
        if (n > frameCount - got) n = frameCount - got;
        n = ka_deck_ready(deck, n);
        uint32_t ready = ka_deck_ready(old, n);
        if (ready > 0 || !(route & CUTS)) n = ready;
        if (n == 0) return got;
        uint32_t there = ka_deck_read_ready(deck, dst, n);
        equalise(o, route & 1, dst, there, n);
        ka_deck_fall_silent(deck, dst, there, o->sampleRate / RAMPS_PER_SECOND);
        equalise(o, !(route & 1), o->old, ka_deck_read_held(old, o->old, n, o->last), n);
        ka_crossfade_mix(&o->crossfade, dst, o->old, n, o->channels);
        got += n;
        dst += (size_t)n * o->channels;
        if (ka_crossfade_left(&o->crossfade) > 0) continue;
        atomic_fetch_and(&o->route, ka_crossfade_has_risen(&o->crossfade) ? ~(OVERLAPS | CUTS | RISES) : ~(OVERLAPS | CUTS));
        *goesOn = 1;
        return got;
    }
    return got;
}

/* The next frames along the route, however often it changes within them. Returns how many there were. */
static uint32_t read_route(ka_output* o, float* dst, uint32_t frameCount)
{
    uint32_t got = 0;
    int goesOn = 1;
    while (goesOn && got < frameCount) {
        uint32_t route = atomic_load(&o->route);
        float* to = dst + (size_t)got * o->channels;
        goesOn = 0;
        got += route & OVERLAPS ? read_both(o, route, to, frameCount - got, &goesOn) : read_one(o, route, to, frameCount - got, &goesOn);
    }
    return got;
}

static uint32_t read_decks(ka_output* o, float* dst, uint32_t frameCount)
{
    atomic_store(&o->reading, 1);
    uint32_t got = read_route(o, dst, frameCount);
    atomic_store(&o->reading, 0);
    return got;
}

/* What the equaliser has lifted above full scale is cut off there. Without it the frames stay as they are. */
static void clip(float* frames, size_t samples)
{
    for (size_t i = 0; i < samples; i++) {
        if (frames[i] > 1.0f) frames[i] = 1.0f;
        else if (frames[i] < -1.0f) frames[i] = -1.0f;
    }
}

static void apply_fades(ka_output* o, float* frames, uint32_t frameCount)
{
    ka_fade_apply(&o->fade, frames, frameCount, o->channels);
    ka_fade_apply(&o->cut, frames, frameCount, o->channels);
}

/* The next frames to be heard: from the decks, then through the processing, which acts at once
 * because it comes after their rings. Devices and the capture output all play what this makes. It runs
 * on the audio thread: it never allocates, locks, waits or calls managed code. Returns how many
 * frames there were. *wanted receives how many it asked the decks for: fewer than frameCount where a
 * fade out ends, none after it. */
static uint32_t render(ka_output* o, float* dst, uint32_t frameCount, uint32_t* wanted)
{
    *wanted = ka_fade_begin(&o->fade, ka_fade_begin(&o->cut, frameCount));
    if (*wanted != 0) atomic_store(&o->heldFrames, 0); /* before a fade can end: the hold after it starts at 0 */
    o->equalised = 0;
    uint32_t got = read_decks(o, dst, *wanted);
    ka_gain_apply(&o->volume, dst, got, o->channels);
    apply_fades(o, dst, got);
    if (o->equalised) clip(dst, (size_t)got * o->channels);
    atomic_fetch_add_explicit(&o->framesConsumed, got, memory_order_relaxed);
    if (*wanted < frameCount) memset(o->last, 0, sizeof o->last); /* it is silent from here on */
    return got;
}

/* What the device plays next: renders, zeroes what is missing, and counts what the decks should have had. */
static void play(ka_output* o, ma_device* device, float* dst, uint32_t frameCount)
{
    atomic_fetch_add_explicit(&o->ticks, 1, memory_order_relaxed);
    if (device->playback.internalSampleRate != o->sampleRate || atomic_load(&o->failed)) {
        /* The system has moved the stream to a device with another rate, which miniaudio would resample to; or the
         * host was told that the output is lost, and goes on from here on another. */
        memset(dst, 0, (size_t)frameCount * o->channels * sizeof(float));
        return;
    }
    uint32_t wanted;
    uint32_t got = render(o, dst, frameCount, &wanted);
    if (wanted == 0) { /* added in one step, as somebody may be waiting for the number to be reached */
        uint32_t held = atomic_load(&o->heldFrames);
        if (held <= UINT32_MAX - frameCount) atomic_store(&o->heldFrames, held + frameCount);
    }
    if (got == frameCount) return;
    float* missing = dst + (size_t)got * o->channels;
    memset(missing, 0, (size_t)(frameCount - got) * o->channels * sizeof(float));
    if (got == wanted) return;
    fall_silent(o);
    apply_fades(o, missing, wanted - got); /* a fade goes on, and so ends, without frames */
    if (expects_data(o))
        atomic_fetch_add_explicit(&o->underrunFrames, wanted - got, memory_order_relaxed);
}

/* In exclusive mode a device takes integers, which miniaudio would not make exactly. */
static void to_device_format(const ka_output* o, void* frames, uint32_t frameCount)
{
    if (o->isExclusive) ka_f32_to_s32_exact(frames, frames, (size_t)frameCount * o->channels);
}

/* Frames of an exclusive device that has more channels than the sound: that is on the first ones, and the others are
 * silent. miniaudio would mix it for all of them, and not exactly. */
static void spread(const ka_output* o, int32_t* frames, uint32_t frameCount, uint32_t channels)
{
    if (channels == o->channels) return;
    while (frameCount-- > 0) { /* from the last one on, as they are in the same place */
        int32_t* to = frames + (size_t)frameCount * channels;
        memmove(to, frames + (size_t)frameCount * o->channels, o->channels * sizeof *to);
        memset(to + o->channels, 0, (channels - o->channels) * sizeof *to);
    }
}

static void move_to_low_end(int32_t* samples, size_t count)
{
    for (size_t i = 0; i < count; i++) samples[i] >>= 8;
}

/* The device's callback. */
static void on_data(ma_device* device, void* output, const void* input, ma_uint32 frameCount)
{
    ka_output* o = (ka_output*)device->pUserData;
    (void)input;
    play(o, device, (float*)output, frameCount);
    to_device_format(o, output, frameCount);
    spread(o, (int32_t*)output, frameCount, device->playback.channels);
    if (o->isLow24) move_to_low_end((int32_t*)output, (size_t)frameCount * device->playback.channels);
}

/* ---------------------------------------------------------------- lifecycle */

static int open_context(int backend, ma_context* context)
{
    ma_backend nullBackend[] = { ma_backend_null };
    ma_context_config cfg = ma_context_config_init();
    ma_result r = backend == KA_BACKEND_NULL
        ? ma_context_init(nullBackend, 1, &cfg, context)
        : ma_context_init(NULL, 0, &cfg, context);
    return r == MA_SUCCESS ? KA_OK : KA_ERROR_NO_DEVICE;
}

/* The context that opens devices exclusively. Only ALSA can do that on Linux, whatever shared mode plays through: when that is
 * not ALSA, it is `cards`, which this opens if *cardsReady doesn't say that it is. NULL when there is no ALSA. */
static ma_context* find_exclusive_context(int backend, ma_context* shared, ma_context* cards, int* cardsReady)
{
#if defined(MA_SUPPORT_ALSA)
    if (backend == KA_BACKEND_DEVICE && shared->backend != ma_backend_alsa) {
        ma_backend alsa[] = { ma_backend_alsa };
        ma_context_config cfg = ma_context_config_init();
        if (!*cardsReady) *cardsReady = ma_context_init(alsa, 1, &cfg, cards) == MA_SUCCESS;
        return *cardsReady ? cards : NULL;
    }
#endif
    (void)backend; (void)cards; (void)cardsReady;
    return shared;
}

static int list_devices(int backend, int exclusive, ka_device* devices, int capacity)
{
    ma_context* contexts = (ma_context*)malloc(2 * sizeof *contexts);
    int cardsReady = 0;
    if (!contexts) return KA_ERROR_OUT_OF_MEMORY;
    int result = open_context(backend, contexts);
    if (result == KA_OK) {
        ma_context* context = exclusive ? find_exclusive_context(backend, contexts, contexts + 1, &cardsReady) : contexts;
        if (!context) result = 0;
        else if (exclusive && context->backend == ma_backend_alsa) result = ka_devices_list_cards(contexts, context, devices, capacity);
        else result = ka_devices_list(context, devices, capacity);
        if (!exclusive && result > 0) {
            ma_context* cards = find_exclusive_context(backend, contexts, contexts + 1, &cardsReady);
            if (cards && cards->backend == ma_backend_alsa) ka_devices_find_cards(contexts, cards, devices, result < capacity ? result : capacity);
        }
        if (cardsReady) ma_context_uninit(contexts + 1);
        ma_context_uninit(contexts);
    }
    free(contexts);
    return result;
}

KA_API int ka_list_devices(int backend, int exclusive, ka_device* devices, int capacity)
{
    if ((backend != KA_BACKEND_DEVICE && backend != KA_BACKEND_NULL) || capacity < 0 || (capacity && !devices)) return KA_ERROR_INVALID_ARGUMENT;
    return list_devices(backend, exclusive, devices, capacity);
}

KA_API int ka_output_create(int backend, ka_output** output)
{
    if (!output || backend < KA_BACKEND_DEVICE || backend > KA_BACKEND_NULL) return KA_ERROR_INVALID_ARGUMENT;
    *output = NULL;
    ka_output* o = (ka_output*)calloc(1, sizeof *o);
    if (!o) return KA_ERROR_OUT_OF_MEMORY;
    o->backend = backend;
    ka_gain_init(&o->volume, 1.0f);
    ka_fade_init(&o->fade, 1);
    ka_fade_init(&o->cut, 1);
    atomic_init(&o->framesConsumed, 0);
    atomic_init(&o->underrunFrames, 0);
    atomic_init(&o->route, 0);
    ka_crossfade_init(&o->crossfade, 1);
    for (int i = 0; i < DECKS; i++) ka_equaliser_init(&o->equalisers[i]);
    atomic_init(&o->reading, 0);
    atomic_init(&o->heldFrames, 0);
    atomic_init(&o->captureRunning, 0);
    atomic_init(&o->draining, 0);
    atomic_init(&o->deviceRunning, 0);
    atomic_init(&o->failed, 0);
    atomic_init(&o->ticks, 0);
    atomic_init(&o->stopRequested, 0);
    atomic_init(&o->events, 0);
    if (ma_event_init(&o->eventSignal) != MA_SUCCESS) { free(o); return KA_ERROR_OUT_OF_MEMORY; }
    if (ma_mutex_init(&o->messageLock) != MA_SUCCESS) { ma_event_uninit(&o->eventSignal); free(o); return KA_ERROR_OUT_OF_MEMORY; }
    if (ma_mutex_init(&o->equaliserLock) != MA_SUCCESS) {
        ma_mutex_uninit(&o->messageLock);
        ma_event_uninit(&o->eventSignal);
        free(o);
        return KA_ERROR_OUT_OF_MEMORY;
    }
    if (ma_mutex_init(&o->watchedLock) != MA_SUCCESS) {
        ma_mutex_uninit(&o->equaliserLock);
        ma_mutex_uninit(&o->messageLock);
        ma_event_uninit(&o->eventSignal);
        free(o);
        return KA_ERROR_OUT_OF_MEMORY;
    }

    if (backend != KA_BACKEND_CAPTURE) {
        if (open_context(backend, &o->context) != KA_OK) {
            ma_mutex_uninit(&o->watchedLock);
            ma_mutex_uninit(&o->equaliserLock);
            ma_mutex_uninit(&o->messageLock);
            ma_event_uninit(&o->eventSignal);
            free(o);
            return KA_ERROR_NO_DEVICE;
        }
        o->contextReady = 1;
        ma_log_register_callback(ma_context_get_log(&o->context), ma_log_callback_init(on_log, o));
        ka_output_watch_devices(o, o->context.backend);
    }
    *output = o;
    return KA_OK;
}

KA_API void ka_output_destroy(ka_output* o)
{
    if (!o) return;
    ka_output_close(o);
    ka_device_watch_stop(o->deviceWatch);
    if (o->cardsReady) ma_context_uninit(&o->cards);
    if (o->contextReady) ma_context_uninit(&o->context);
    ma_mutex_uninit(&o->watchedLock);
    ma_mutex_uninit(&o->equaliserLock);
    ma_mutex_uninit(&o->messageLock);
    ma_event_uninit(&o->eventSignal);
    free(o);
}

static ma_context* exclusive_context(ka_output* o)
{
    int wasReady = o->cardsReady;
    ma_context* context = find_exclusive_context(o->backend, &o->context, &o->cards, &o->cardsReady);
    if (o->cardsReady && !wasReady) ma_log_register_callback(ma_context_get_log(&o->cards), ma_log_callback_init(on_log, o));
    return context;
}

KA_API int ka_output_list_devices(ka_output* o, ka_device* devices, int capacity)
{
    if (!o || capacity < 0 || (capacity && !devices)) return KA_ERROR_INVALID_ARGUMENT;
    if (!o->contextReady) return 0;
    int count = ka_devices_list(&o->context, devices, capacity);
    /* PulseAudio's connection is gone for good once the server was restarted; a new one finds it. */
    if (count < 0) count = list_devices(o->backend, 0, devices, capacity);
    ma_context* cards = count < 0 ? NULL : exclusive_context(o);
    if (!cards || cards->backend != ma_backend_alsa) return count;
    int listed = count < capacity ? count : capacity;
    return count + ka_devices_list_cards(&o->context, cards, devices ? devices + listed : NULL, capacity - listed);
}

ma_device_config ka_output_device_config(ka_output* o, uint32_t channels, const ma_device_id* id, int exclusive, uint32_t sampleRate)
{
    ma_device_config cfg = ma_device_config_init(ma_device_type_playback);
    cfg.playback.pDeviceID = id;                /* NULL: the default device, which Core Audio and PulseAudio follow by themselves */
    /* From s32 with the device's own channels (0) miniaudio only cuts off bits. The search for a format then takes stereo if it can.
     * The null backend has no such search. */
    cfg.playback.format = exclusive ? ma_format_s32 : ma_format_f32;
    cfg.playback.channels = exclusive && o->backend == KA_BACKEND_DEVICE ? 0 : channels;
    cfg.playback.shareMode = exclusive ? ma_share_mode_exclusive : ma_share_mode_shared;
    cfg.sampleRate = exclusive ? sampleRate : 0; /* the device's own rate: Kitara resamples, not miniaudio */
    cfg.dataCallback = on_data;
    cfg.notificationCallback = on_notification;
    cfg.pUserData = o;
    cfg.noPreSilencedOutputBuffer = MA_TRUE;    /* on_data writes every sample */
    cfg.noClip = MA_TRUE;
    /* Else miniaudio asks for a period more than it has written, and a stop loses that: has_played_out counts only what the device holds. The callback then
     * gets as many frames as the system wants, which can be another number each time. */
    cfg.noFixedSizedCallback = MA_TRUE;
    cfg.wasapi.noAutoConvertSRC = MA_TRUE;      /* the Windows mixer never resamples behind Kitara's back */
    cfg.wasapi.noAutoStreamRouting = MA_TRUE;   /* nor does miniaudio, moving to another default device: the host reopens */
    return cfg;
}

ma_device* ka_output_device(ka_output* o) { return &o->device; }
ma_context* ka_output_context(ka_output* o) { return &o->context; }
ka_device_watch* ka_output_device_watch(ka_output* o) { return o->deviceWatch; }

static ma_result init_device(ka_output* o, uint32_t channels, const ma_device_id* id, int exclusive, uint32_t sampleRate)
{
    ma_context* context = exclusive ? exclusive_context(o) : &o->context;
    ma_device_config cfg = ka_output_device_config(o, channels, id, exclusive, sampleRate);
    ma_result result = ma_device_init(context, &cfg, &o->device);
    if (result != MA_SUCCESS || o->device.sampleRate == o->device.playback.internalSampleRate) return result;
    ma_device_uninit(&o->device); /* not every system refuses a rate: miniaudio would resample */
    return MA_FORMAT_NOT_SUPPORTED;
}

/* Exclusively, at the rate or, if the device says that it doesn't have that, at its own one. */
static int open_exclusively(ka_output* o, uint32_t channels, uint32_t sampleRate, const ma_device_id* id)
{
    ma_result result = init_device(o, channels, id, 1, sampleRate);
    if (result == MA_FORMAT_NOT_SUPPORTED && sampleRate != 0) result = init_device(o, channels, id, 1, 0);
    if (result == MA_SUCCESS) return KA_OK;
    int isAlsa = exclusive_context(o)->backend == ma_backend_alsa;
    if (result == MA_BUSY || (isAlsa && result == MA_UNAVAILABLE)) return KA_ERROR_DEVICE_IN_USE; /* ALSA's "try again" */
    /* Without the device, or Windows's audio service, no mode works. After any other failure shared mode still may. */
    int isGone = result == MA_UNAVAILABLE || result == MA_NOT_CONNECTED || (isAlsa && result == MA_DOES_NOT_EXIST) || ka_device_watch_is_gone(o->deviceWatch, id);
    return isGone ? KA_ERROR_NO_DEVICE : KA_ERROR_EXCLUSIVE_REFUSED;
}

/* Puts the id that the device has in the mode it is to be opened in, which is another one on Linux, in the place of *deviceId,
 * with `text` to hold it. */
static int find_in_mode(ka_output* o, const char** deviceId, char* text, size_t size, int exclusive)
{
    int isCard = *deviceId && ka_devices_is_card(*deviceId);
    if (!*deviceId || isCard == (exclusive != 0)) return exclusive && !exclusive_context(o) ? KA_ERROR_NO_DEVICE : KA_OK;
    ma_context* cards = exclusive_context(o);
    if (!cards) return exclusive ? KA_ERROR_EXCLUSIVE_REFUSED : KA_ERROR_NOT_SHARED;
    if (cards->backend != ma_backend_alsa) return KA_OK;
    if (exclusive) {
        if (ka_devices_find_card(&o->context, cards, *deviceId, text, size)) return KA_ERROR_EXCLUSIVE_REFUSED;
    } else if (ka_devices_find_shared(&o->context, cards, *deviceId, text, size)) {
        return KA_ERROR_NOT_SHARED;
    }
    *deviceId = text;
    return KA_OK;
}

/* Opens the consumer and empty decks for it. What happens to the sound on the way (the route, the fades) is the caller's. */
static int open_consumer(ka_output* o, uint32_t channels, uint32_t sampleRate, const char* deviceId, int exclusive)
{
    uint32_t rate = sampleRate;
    if (exclusive && channels != 2) return KA_ERROR_INVALID_ARGUMENT;
    if (exclusive && !deviceId && o->backend != KA_BACKEND_CAPTURE) return KA_ERROR_INVALID_ARGUMENT; /* nobody loses a device that wasn't named */
    atomic_store(&o->failed, 0);
    if (o->backend == KA_BACKEND_CAPTURE) {
        if (rate == 0) rate = CAPTURE_DEFAULT_RATE;
    } else {
        ma_device_id id;
        ma_device_info info;
        char text[sizeof ((ka_device*)0)->id];
        int found = find_in_mode(o, &deviceId, text, sizeof text, exclusive);
        if (found != KA_OK) return found;
        ma_backend backend = exclusive ? exclusive_context(o)->backend : o->context.backend;
        if (deviceId && ka_devices_find_id(backend, deviceId, &id)) return KA_ERROR_NO_DEVICE;
        o->followsDefault = !deviceId;
        /* Before it opens: a change in between is then only noticed twice. */
        if (o->followsDefault && o->deviceWatch && ka_devices_get_default(&o->context, &info) == 0) o->defaultId = info.id;

        int opened = exclusive ? open_exclusively(o, channels, sampleRate, &id)
            : init_device(o, channels, deviceId ? &id : NULL, 0, 0) == MA_SUCCESS ? KA_OK : KA_ERROR_NO_DEVICE;
        if (opened != KA_OK) return opened;
        o->deviceOpen = 1;
        ka_output_watch_for(o, &o->device.playback.id); /* the default one's too */
        rate = o->device.sampleRate;
        if (!exclusive && sampleRate != 0 && sampleRate != rate) {
            ka_output_close(o);
            return KA_ERROR_FORMAT_UNSUPPORTED;
        }
    }

    for (int i = 0; i < DECKS; i++) { /* 1 s each */
        if (ka_deck_init(&o->decks[i], channels, rate, rate / SPARES_PER_SECOND) == 0) continue;
        while (i-- > 0) ka_deck_uninit(&o->decks[i]);
        ka_output_close(o);
        return KA_ERROR_OUT_OF_MEMORY;
    }
    o->decksReady = 1;
    o->channels = channels;
    o->sampleRate = rate;
    o->isExclusive = exclusive != 0;
    o->isLow24 = o->isExclusive && o->deviceOpen && ka_cards_wants_low_24(&o->device);
    ma_mutex_lock(&o->equaliserLock);
    for (int i = 0; i < DECKS; i++) ka_equaliser_open(&o->equalisers[i], rate, rate / RAMPS_PER_SECOND);
    ma_mutex_unlock(&o->equaliserLock);
    atomic_store(&o->framesConsumed, 0);
    atomic_store(&o->underrunFrames, 0);
    return KA_OK;
}

KA_API int ka_output_open(ka_output* o, uint32_t channels, uint32_t sampleRate, const char* deviceId, int exclusive, uint32_t* actualSampleRate)
{
    if (!o || channels == 0 || channels > MAX_CHANNELS) return KA_ERROR_INVALID_ARGUMENT;
    ka_output_close(o);
    int result = open_consumer(o, channels, sampleRate, deviceId, exclusive);
    if (result != KA_OK) return result;
    uint32_t ramp = o->sampleRate / RAMPS_PER_SECOND;
    ka_fade_init(&o->fade, ramp);
    ka_fade_init(&o->cut, ramp);
    o->isSilenced = 0;
    ka_crossfade_init(&o->crossfade, ramp);
    atomic_store(&o->route, 0);
    if (actualSampleRate) *actualSampleRate = o->sampleRate;
    return KA_OK;
}

KA_API int ka_output_reopen(ka_output* o, uint32_t sampleRate, const char* deviceId, int exclusive, uint32_t* actualSampleRate)
{
    if (!o) return KA_ERROR_NOT_OPEN;
    ka_output_close(o);
    uint32_t channels = o->closedChannels, from = o->closedSampleRate;
    if (channels == 0) return KA_ERROR_NOT_OPEN;
    int result = open_consumer(o, channels, sampleRate, deviceId, exclusive);
    if (result != KA_OK) return result;
    uint32_t to = o->sampleRate, ramp = to / RAMPS_PER_SECOND;
    ka_fade_change_rate(&o->fade, ramp, from, to);
    ka_crossfade_change_rate(&o->crossfade, ramp, from, to);
    ka_fade_init(&o->cut, ramp);
    if (o->isSilenced) ka_fade_in(&o->cut, ramp, 0);
    o->isSilenced = 0;
    uint32_t route = atomic_load(&o->route) & ~JOINS;
    if (route & CUTS) route &= ~(CUTS | OVERLAPS);
    atomic_store(&o->route, route);
    if (actualSampleRate) *actualSampleRate = to;
    return KA_OK;
}

KA_API int ka_output_has_default_moved(ka_output* o)
{
    if (!o || !o->deviceOpen || !o->followsDefault) return 0;
    ma_device_info info;
    int isThere = ka_devices_get_default(&o->context, &info) == 0;
    return ka_devices_has_default_moved(o->context.backend, &o->defaultId, o->sampleRate, o->device.playback.internalSampleRate, isThere ? &info : NULL);
}

KA_API int ka_output_has_failed(ka_output* o)
{
    return o && atomic_load(&o->failed);
}

KA_API int64_t ka_output_ticks(ka_output* o)
{
    return !o || o->backend == KA_BACKEND_CAPTURE ? -1 : (int64_t)atomic_load_explicit(&o->ticks, memory_order_relaxed);
}

static int consumer_may_run(ka_output* o)
{
    return o->backend == KA_BACKEND_CAPTURE ? atomic_load(&o->captureRunning)
                                            : (o->deviceOpen && ma_device_is_started(&o->device));
}

KA_API int ka_output_start(ka_output* o)
{
    if (!o || !o->decksReady) return KA_ERROR_NOT_OPEN;
    if (consumer_may_run(o)) return KA_OK;
    /* Nothing sounds yet, so nothing need glide: a change made while stopped holds from the first frame. */
    ka_gain_settle(&o->volume, o->sampleRate / RAMPS_PER_SECOND);
    for (int i = 0; i < DECKS; i++) ka_equaliser_settle(&o->equalisers[i]);
    memset(o->last, 0, sizeof o->last);
    if (o->backend == KA_BACKEND_CAPTURE) {
        atomic_store(&o->captureRunning, 1);
        return KA_OK;
    }
    atomic_store(&o->stopRequested, 0);
    atomic_store(&o->deviceRunning, 1);
    if (ma_device_start(&o->device) != MA_SUCCESS) {
        atomic_store(&o->deviceRunning, 0);
        return KA_ERROR_DEVICE_FAILED;
    }
    return KA_OK;
}

KA_API int ka_output_stop(ka_output* o)
{
    if (!o || !o->decksReady) return KA_ERROR_NOT_OPEN;
    if (o->backend == KA_BACKEND_CAPTURE) {
        atomic_store(&o->captureRunning, 0);
        return KA_OK;
    }
    atomic_store(&o->stopRequested, 1);
    atomic_store(&o->deviceRunning, 0);
    if (ma_device_is_started(&o->device) && ma_device_stop(&o->device) != MA_SUCCESS) return KA_ERROR_DEVICE_FAILED;
    return KA_OK;
}

KA_API void ka_output_close(ka_output* o)
{
    if (!o) return;
    atomic_store(&o->captureRunning, 0);
    while (atomic_load(&o->draining)) { } /* as closing a device waits for its thread */
    if (o->deviceOpen) {
        atomic_store(&o->stopRequested, 1);
        atomic_store(&o->deviceRunning, 0);
        ka_output_watch_for(o, NULL);
        /* Closing waits for the device's thread, which can wait for a device that has gone: up to 5 s on Windows, and for
         * ever on ALSA and PulseAudio. Only a stop wakes it. Core Audio has no such thread, and there it is the stop that can wait for ever. */
        if (o->device.pContext->backend != ma_backend_coreaudio && ma_device_is_started(&o->device)) ma_device_stop(&o->device);
        ma_device_uninit(&o->device);
        o->deviceOpen = 0;
    }
    if (o->decksReady) {
        for (int i = 0; i < DECKS; i++) ka_deck_uninit(&o->decks[i]);
        o->decksReady = 0;
        ma_mutex_lock(&o->equaliserLock);
        for (int i = 0; i < DECKS; i++) ka_equaliser_close(&o->equalisers[i]);
        ma_mutex_unlock(&o->equaliserLock);
    }
    if (o->channels) {
        o->closedChannels = o->channels;
        o->closedSampleRate = o->sampleRate;
    }
    o->channels = o->sampleRate = 0;
    o->isExclusive = o->isLow24 = 0;
}

/* ---------------------------------------------------------------- producer side */

static ka_deck* deck_of(ka_output* o, int deck)
{
    return o && o->decksReady && deck >= 0 && deck < DECKS ? &o->decks[deck] : NULL;
}

KA_API uint32_t ka_output_write(ka_output* o, int deck, const float* frames, uint32_t frameCount)
{
    ka_deck* d = deck_of(o, deck);
    return d && frames ? ka_deck_write(d, frames, frameCount) : 0;
}

KA_API uint32_t ka_output_writable(ka_output* o, int deck)
{
    ka_deck* d = deck_of(o, deck);
    return d ? ka_ring_writable(&d->ring) : 0;
}

KA_API uint32_t ka_output_flush(ka_output* o, int deck, const float* frames, uint32_t frameCount)
{
    ka_deck* d = deck_of(o, deck);
    return d ? ka_deck_flush(d, frames, frames ? frameCount : 0, consumer_may_run(o)) : 0;
}

KA_API int ka_output_resize_deck(ka_output* o, int deck, uint32_t milliseconds)
{
    if (!o || !o->decksReady) return KA_ERROR_NOT_OPEN;
    ka_deck* d = deck_of(o, deck);
    uint64_t frames = (uint64_t)o->sampleRate * milliseconds / 1000;
    if (!d || frames == 0 || frames > UINT32_MAX / 2) return KA_ERROR_INVALID_ARGUMENT;
    int resized = ka_deck_resize(d, (uint32_t)frames);
    return resized < 0 ? KA_ERROR_OUT_OF_MEMORY : resized;
}

KA_API void ka_output_end_of_stream(ka_output* o, int deck, int complete)
{
    ka_deck* d = deck_of(o, deck);
    if (d) ka_deck_end(d, complete);
}

KA_API uint64_t ka_output_read_position(ka_output* o, int deck)
{
    ka_deck* d = deck_of(o, deck);
    return d ? ka_ring_read_position(&d->ring) : 0;
}

/* ---------------------------------------------------------------- which deck plays */

KA_API int ka_output_playing_deck(ka_output* o)
{
    return o ? (int)(atomic_load(&o->route) & 1) : 0;
}

KA_API int ka_output_is_overlapping(ka_output* o)
{
    return o && (atomic_load(&o->route) & OVERLAPS);
}

KA_API void ka_output_end_overlap(ka_output* o)
{
    if (!o) return;
    uint32_t route = atomic_load(&o->route);
    while ((route & OVERLAPS) && !atomic_compare_exchange_weak(&o->route, &route, route | CUTS)) { }
}

/* Any later read sees the route as it is now. As in a flush of the ring, this waits for one read at most. */
static void wait_for_read(ka_output* o)
{
    while (atomic_load(&o->reading)) { }
}

static int join(ka_output* o, uint64_t overlapStart, uint32_t overlapFrames, uint32_t riseFrames)
{
    wait_for_read(o); /* one that began before the last join was taken back may still be at how that was to be */
    o->overlapStart = overlapStart;
    o->overlapFrames = overlapFrames;
    o->riseFrames = riseFrames;
    return (int)(atomic_fetch_or(&o->route, JOINS) & 1);
}

KA_API int ka_output_set_join(ka_output* o, int joins)
{
    if (!o) return 0;
    return joins ? join(o, 0, 0, 0) : (int)(atomic_fetch_and(&o->route, ~JOINS) & 1);
}

KA_API int ka_output_set_overlapping_join(ka_output* o, uint64_t start, uint32_t frameCount, uint32_t fadeInFrames)
{
    return o ? join(o, start, frameCount, fadeInFrames) : 0;
}

KA_API void ka_output_play_deck(ka_output* o, int deck)
{
    if (!deck_of(o, deck)) return;
    atomic_store(&o->route, (uint32_t)deck);
    /* A read that began before may still be at the other deck, which is about to take another stream. */
    wait_for_read(o);
}

/* ---------------------------------------------------------------- processing */

KA_API void ka_output_set_volume(ka_output* o, float gain)
{
    if (o) ka_gain_set(&o->volume, gain);
}

KA_API int ka_output_set_equaliser(ka_output* o, int deck, double preAmp, const double* gains, uint32_t bands)
{
    if (!o || deck < 0 || deck >= DECKS) return KA_ERROR_INVALID_ARGUMENT;
    ma_mutex_lock(&o->equaliserLock);
    int refused = ka_equaliser_set(&o->equalisers[deck], preAmp, gains, bands);
    ma_mutex_unlock(&o->equaliserLock);
    return refused ? KA_ERROR_INVALID_ARGUMENT : KA_OK;
}

static uint32_t frames_in(const ka_output* o, uint32_t milliseconds)
{
    return (uint32_t)((uint64_t)o->sampleRate * milliseconds / 1000);
}

KA_API void ka_output_fade_out(ka_output* o, uint32_t milliseconds)
{
    if (o && o->decksReady) ka_fade_out(&o->fade, frames_in(o, milliseconds), consumer_may_run(o));
}

KA_API void ka_output_fade_in(ka_output* o, uint32_t milliseconds)
{
    if (!o || !o->decksReady) return;
    /* Nothing sounds, so this alone says how the sound begins: also when the device was changed just before. */
    if (!consumer_may_run(o) || ka_fade_is_out(&o->fade)) ka_fade_in(&o->cut, 0, consumer_may_run(o));
    ka_fade_in(&o->fade, frames_in(o, milliseconds), consumer_may_run(o));
}

KA_API void ka_output_silence(ka_output* o)
{
    if (!o || !o->decksReady) return;
    o->isSilenced = 1;
    ka_fade_out(&o->cut, 0, consumer_may_run(o));
}

/* What the device took before the hold has been heard, as far as stopping or closing the device would keep it from that. */
static int has_played_out(ka_output* o)
{
    if (!o->deviceOpen) return 1;
    return atomic_load(&o->heldFrames) >= ka_devices_lost_on_close(o->device.pContext->backend, o->isExclusive, o->device.playback.internalPeriodSizeInFrames, o->device.playback.internalPeriods);
}

KA_API int ka_output_is_silenced(ka_output* o)
{
    if (!o || !o->isSilenced) return 0;
    if (!consumer_may_run(o) || atomic_load(&o->failed)) return 1;
    /* Held by a fade, no frame is taken either: the cut does not get on then, nor need it. */
    return (ka_fade_is_out(&o->cut) || ka_fade_is_out(&o->fade)) && has_played_out(o);
}

KA_API int ka_output_is_faded_out(ka_output* o)
{
    return o && ka_fade_is_out(&o->fade);
}

KA_API uint64_t ka_output_frames_consumed(ka_output* o)
{
    return o ? atomic_load_explicit(&o->framesConsumed, memory_order_relaxed) : 0;
}

KA_API uint64_t ka_output_underrun_frames(ka_output* o)
{
    return o ? atomic_load_explicit(&o->underrunFrames, memory_order_relaxed) : 0;
}

/* ---------------------------------------------------------------- capture */

static uint32_t drain(ka_output* o, float* dst, uint32_t frameCount)
{
    /* Read first: from here on every frame of a stream that has ended is in its deck. */
    int ended[DECKS];
    for (int i = 0; i < DECKS; i++) ended[i] = !ka_deck_expects_data(&o->decks[i]);
    uint32_t wanted;
    uint32_t got = render(o, dst, frameCount, &wanted);
    /* As in on_data, but only where no frames follow: a reader that is faster than time finds a
     * deck dry while they are only late. */
    int playing = ka_output_playing_deck(o);
    if (ended[playing] && (ended[!playing] || !ka_output_is_overlapping(o)) && got < wanted) {
        fall_silent(o);
        apply_fades(o, dst + (size_t)got * o->channels, wanted - got);
    }
    return got;
}

KA_API uint32_t ka_output_capture_drain(ka_output* o, float* dst, uint32_t frameCount)
{
    if (!o || o->backend != KA_BACKEND_CAPTURE || !dst) return 0;
    atomic_store(&o->draining, 1);
    uint32_t got = atomic_load(&o->captureRunning) ? drain(o, dst, frameCount) : 0;
    atomic_store(&o->draining, 0);
    return got;
}

KA_API uint32_t ka_output_capture_drain_s32(ka_output* o, int32_t* dst, uint32_t frameCount)
{
    if (!o || !o->isExclusive) return 0;
    uint32_t got = ka_output_capture_drain(o, (float*)dst, frameCount);
    to_device_format(o, dst, got);
    return got;
}

KA_API int ka_output_capture_raise(ka_output* o, uint32_t events, const char* message)
{
    if (!o || o->backend != KA_BACKEND_CAPTURE) return KA_ERROR_INVALID_ARGUMENT;
    if (events & KA_EVENT_DEVICE_LOST) atomic_store(&o->captureRunning, 0);
    post_events(o, events & (KA_EVENT_DEVICE_LOST | KA_EVENT_ERROR | KA_EVENT_DEFAULT_CHANGED), message);
    return KA_OK;
}

/* ---------------------------------------------------------------- events */

KA_API uint32_t ka_output_wait_events(ka_output* o)
{
    if (!o) return KA_EVENT_WAKE;
    for (;;) {
        uint32_t pending = settle_events(o, atomic_exchange(&o->events, 0));
        if (pending) return pending;
        ma_event_wait(&o->eventSignal);
    }
}

KA_API void ka_output_wake(ka_output* o)
{
    if (o) post_events(o, KA_EVENT_WAKE, NULL);
}

KA_API int ka_output_error_message(ka_output* o, char* buffer, int bufferSize)
{
    if (!o || !buffer || bufferSize <= 0) return 0;
    ma_mutex_lock(&o->messageLock);
    int n = snprintf(buffer, (size_t)bufferSize, "%s", o->message);
    ma_mutex_unlock(&o->messageLock);
    return n < 0 ? 0 : (n >= bufferSize ? bufferSize - 1 : n);
}

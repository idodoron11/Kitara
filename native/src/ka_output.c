#include "kitara_audio.h"
#include "ka_deck.h"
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
#define JOINS 2u /* in the route, beside the playing deck's number: the other deck follows at its end */

struct ka_output {
    int backend;
    ma_context context;
    int contextReady;
    ma_device device;
    int deviceOpen;
    ka_deck decks[DECKS];
    int decksReady;
    /* The playing deck and JOINS, in one value, so the end of a deck and a host that changes its mind
     * at the same moment never both have their way. The callback changes it only while JOINS is set. */
    _Atomic uint32_t route;
    _Atomic int reading;             /* written by the consumer only: nonzero while it follows the route */
    ka_gain volume;                  /* on the finished mix; outlives close and open */
    ka_fade fade;                    /* on the finished mix, whatever the volume is */
    uint32_t channels;
    uint32_t sampleRate;
    _Atomic uint64_t framesConsumed;
    _Atomic uint64_t underrunFrames; /* silence played while frames were expected */
    _Atomic int captureRunning;   /* capture: the consumer may read */
    _Atomic int deviceRunning;    /* device/null: started and not yet stopped or lost */
    _Atomic int stopRequested;    /* the host asked for the stop that miniaudio reports next */
    _Atomic uint32_t events;
    ma_event eventSignal;
    ma_mutex messageLock;
    char message[256];
};

/* ---------------------------------------------------------------- notifications */

static void post_events(ka_output* o, uint32_t events, const char* message)
{
    if (message) {
        ma_mutex_lock(&o->messageLock);
        snprintf(o->message, sizeof o->message, "%s", message);
        ma_mutex_unlock(&o->messageLock);
    }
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
    }
}

static void on_log(void* user, ma_uint32 level, const char* message)
{
    ka_output* o = (ka_output*)user;
    if (level == MA_LOG_LEVEL_ERROR && atomic_load(&o->deviceRunning))
        post_events(o, KA_EVENT_ERROR, message);
}

/* ---------------------------------------------------------------- the audio callback */

static ka_deck* playing_deck(ka_output* o)
{
    return &o->decks[atomic_load(&o->route) & 1];
}

/* The next frames of the playing deck and, where its stream ends within them and the other deck is to
 * join it, of that one from its first frame. Returns how many there were. */
static uint32_t read_route(ka_output* o, float* dst, uint32_t frameCount)
{
    uint32_t route = atomic_load(&o->route);
    uint32_t got = ka_ring_read(&o->decks[route & 1].ring, dst, frameCount);
    if (got == frameCount || !(route & JOINS) || !ka_deck_is_over(&o->decks[route & 1])) return got;
    uint32_t next = !(route & 1);
    if (!atomic_compare_exchange_strong(&o->route, &route, next)) return got; /* the host was faster: its answer counts from the next read */
    return got + ka_ring_read(&o->decks[next].ring, dst + (size_t)got * o->channels, frameCount - got);
}

static uint32_t read_decks(ka_output* o, float* dst, uint32_t frameCount)
{
    atomic_store(&o->reading, 1);
    uint32_t got = read_route(o, dst, frameCount);
    atomic_store(&o->reading, 0);
    return got;
}

/* The next frames to be heard: from the decks, then through the processing, which acts at once
 * because it comes after their rings. Devices and the capture output all play what this makes. It runs
 * on the audio thread: it never allocates, locks, waits or calls managed code. Returns how many
 * frames there were. *wanted receives how many it asked the decks for: fewer than frameCount where a
 * fade out ends, none after it. */
static uint32_t render(ka_output* o, float* dst, uint32_t frameCount, uint32_t* wanted)
{
    *wanted = ka_fade_begin(&o->fade, frameCount);
    uint32_t got = read_decks(o, dst, *wanted);
    ka_gain_apply(&o->volume, dst, got, o->channels);
    ka_fade_apply(&o->fade, dst, got, o->channels);
    atomic_fetch_add_explicit(&o->framesConsumed, got, memory_order_relaxed);
    return got;
}

/* The device's callback: renders, zeroes what is missing, and counts what the deck should have had. */
static void on_data(ma_device* device, void* output, const void* input, ma_uint32 frameCount)
{
    ka_output* o = (ka_output*)device->pUserData;
    float* dst = (float*)output;
    (void)input;
    uint32_t wanted;
    uint32_t got = render(o, dst, frameCount, &wanted);
    if (got == frameCount) return;
    float* missing = dst + (size_t)got * o->channels;
    memset(missing, 0, (size_t)(frameCount - got) * o->channels * sizeof(float));
    if (got == wanted) return;
    ka_fade_apply(&o->fade, missing, wanted - got, o->channels); /* the fade goes on, and so ends, without frames */
    if (ka_deck_expects_data(playing_deck(o)))
        atomic_fetch_add_explicit(&o->underrunFrames, wanted - got, memory_order_relaxed);
}

/* ---------------------------------------------------------------- lifecycle */

KA_API int ka_output_create(int backend, ka_output** output)
{
    if (!output || backend < KA_BACKEND_DEVICE || backend > KA_BACKEND_NULL) return KA_ERROR_INVALID_ARGUMENT;
    *output = NULL;
    ka_output* o = (ka_output*)calloc(1, sizeof *o);
    if (!o) return KA_ERROR_OUT_OF_MEMORY;
    o->backend = backend;
    ka_gain_init(&o->volume, 1.0f);
    ka_fade_init(&o->fade, 1);
    atomic_init(&o->framesConsumed, 0);
    atomic_init(&o->underrunFrames, 0);
    atomic_init(&o->route, 0);
    atomic_init(&o->reading, 0);
    atomic_init(&o->captureRunning, 0);
    atomic_init(&o->deviceRunning, 0);
    atomic_init(&o->stopRequested, 0);
    atomic_init(&o->events, 0);
    if (ma_event_init(&o->eventSignal) != MA_SUCCESS) { free(o); return KA_ERROR_OUT_OF_MEMORY; }
    if (ma_mutex_init(&o->messageLock) != MA_SUCCESS) { ma_event_uninit(&o->eventSignal); free(o); return KA_ERROR_OUT_OF_MEMORY; }

    if (backend != KA_BACKEND_CAPTURE) {
        ma_backend nullBackend[] = { ma_backend_null };
        ma_context_config cfg = ma_context_config_init();
        ma_result r = backend == KA_BACKEND_NULL
            ? ma_context_init(nullBackend, 1, &cfg, &o->context)
            : ma_context_init(NULL, 0, &cfg, &o->context);
        if (r != MA_SUCCESS) {
            ma_mutex_uninit(&o->messageLock);
            ma_event_uninit(&o->eventSignal);
            free(o);
            return KA_ERROR_NO_DEVICE;
        }
        o->contextReady = 1;
        ma_log_register_callback(ma_context_get_log(&o->context), ma_log_callback_init(on_log, o));
    }
    *output = o;
    return KA_OK;
}

KA_API void ka_output_destroy(ka_output* o)
{
    if (!o) return;
    ka_output_close(o);
    if (o->contextReady) ma_context_uninit(&o->context);
    ma_mutex_uninit(&o->messageLock);
    ma_event_uninit(&o->eventSignal);
    free(o);
}

KA_API int ka_output_open(ka_output* o, uint32_t channels, uint32_t sampleRate, uint32_t* actualSampleRate)
{
    if (!o || channels == 0 || channels > 8) return KA_ERROR_INVALID_ARGUMENT;
    ka_output_close(o);

    uint32_t rate = sampleRate;
    if (o->backend == KA_BACKEND_CAPTURE) {
        if (rate == 0) rate = CAPTURE_DEFAULT_RATE;
    } else {
        ma_device_config cfg = ma_device_config_init(ma_device_type_playback);
        cfg.playback.pDeviceID = NULL;              /* the OS default device, as it is */
        cfg.playback.format = ma_format_f32;
        cfg.playback.channels = channels;
        cfg.playback.shareMode = ma_share_mode_shared;
        cfg.sampleRate = 0;                         /* the device's own rate: Kitara resamples, not miniaudio */
        cfg.dataCallback = on_data;
        cfg.notificationCallback = on_notification;
        cfg.pUserData = o;
        cfg.noPreSilencedOutputBuffer = MA_TRUE;    /* on_data writes every sample */
        cfg.noClip = MA_TRUE;
        cfg.wasapi.noAutoConvertSRC = MA_TRUE;      /* the Windows mixer never resamples behind Kitara's back */
        if (ma_device_init(&o->context, &cfg, &o->device) != MA_SUCCESS) return KA_ERROR_NO_DEVICE;
        o->deviceOpen = 1;
        rate = o->device.sampleRate;
        if (sampleRate != 0 && sampleRate != rate) {
            ka_output_close(o);
            return KA_ERROR_FORMAT_UNSUPPORTED;
        }
    }

    for (int i = 0; i < DECKS; i++) { /* about 1 s each */
        if (ka_deck_init(&o->decks[i], channels, rate, rate / SPARES_PER_SECOND) == 0) continue;
        while (i-- > 0) ka_deck_uninit(&o->decks[i]);
        ka_output_close(o);
        return KA_ERROR_OUT_OF_MEMORY;
    }
    o->decksReady = 1;
    o->channels = channels;
    o->sampleRate = rate;
    ka_fade_init(&o->fade, rate / RAMPS_PER_SECOND);
    atomic_store(&o->framesConsumed, 0);
    atomic_store(&o->underrunFrames, 0);
    atomic_store(&o->route, 0);
    if (actualSampleRate) *actualSampleRate = rate;
    return KA_OK;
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
    /* Nothing sounds yet, so the volume need not glide: a change made while stopped holds from the first frame. */
    ka_gain_settle(&o->volume, o->sampleRate / RAMPS_PER_SECOND);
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
    if (o->deviceOpen) {
        atomic_store(&o->stopRequested, 1);
        atomic_store(&o->deviceRunning, 0);
        ma_device_uninit(&o->device); /* stops the device and waits for its thread */
        o->deviceOpen = 0;
    }
    if (o->decksReady) {
        for (int i = 0; i < DECKS; i++) ka_deck_uninit(&o->decks[i]);
        o->decksReady = 0;
    }
    o->channels = o->sampleRate = 0;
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

KA_API int ka_output_set_join(ka_output* o, int joins)
{
    if (!o) return 0;
    uint32_t before = joins ? atomic_fetch_or(&o->route, JOINS) : atomic_fetch_and(&o->route, ~JOINS);
    return (int)(before & 1);
}

KA_API void ka_output_play_deck(ka_output* o, int deck)
{
    if (!deck_of(o, deck)) return;
    atomic_store(&o->route, (uint32_t)deck);
    /* A read that began before may still be at the other deck, which is about to take another stream.
     * As in a flush of the ring, any later read sees the new route. */
    while (atomic_load(&o->reading)) { /* one read at most */ }
}

/* ---------------------------------------------------------------- processing */

KA_API void ka_output_set_volume(ka_output* o, float gain)
{
    if (o) ka_gain_set(&o->volume, gain);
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
    if (o && o->decksReady) ka_fade_in(&o->fade, frames_in(o, milliseconds), consumer_may_run(o));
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

KA_API uint32_t ka_output_capture_drain(ka_output* o, float* dst, uint32_t frameCount)
{
    if (!o || o->backend != KA_BACKEND_CAPTURE || !o->decksReady || !dst || !atomic_load(&o->captureRunning)) return 0;
    /* Read first: from here on every frame of a stream that has ended is in its deck. */
    int ended[DECKS];
    for (int i = 0; i < DECKS; i++) ended[i] = !ka_deck_expects_data(&o->decks[i]);
    uint32_t wanted;
    uint32_t got = render(o, dst, frameCount, &wanted);
    /* As in on_data, but only where no frames follow: a reader that is faster than time finds a
     * deck dry while they are only late. */
    if (ended[ka_output_playing_deck(o)]) ka_fade_apply(&o->fade, dst + (size_t)got * o->channels, wanted - got, o->channels);
    return got;
}

KA_API int ka_output_capture_raise(ka_output* o, uint32_t events, const char* message)
{
    if (!o || o->backend != KA_BACKEND_CAPTURE) return KA_ERROR_INVALID_ARGUMENT;
    if (events & KA_EVENT_DEVICE_LOST) atomic_store(&o->captureRunning, 0);
    post_events(o, events & (KA_EVENT_DEVICE_LOST | KA_EVENT_ERROR), message);
    return KA_OK;
}

/* ---------------------------------------------------------------- events */

KA_API uint32_t ka_output_wait_events(ka_output* o)
{
    if (!o) return KA_EVENT_WAKE;
    for (;;) {
        uint32_t pending = atomic_exchange(&o->events, 0);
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

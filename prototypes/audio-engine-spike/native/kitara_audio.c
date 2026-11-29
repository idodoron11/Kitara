/*
 * PROTOTYPE (audio engine spike) - throwaway, never merged.
 *
 * Shape under test: the audio callback is native and dumb. It only copies
 * interleaved float frames out of a native lock-free SPSC ring buffer that the
 * C# decode/DSP thread fills. No managed code ever runs on the audio thread.
 */
#define MINIAUDIO_IMPLEMENTATION
#define MA_NO_DECODING
#define MA_NO_ENCODING
#define MA_NO_GENERATION
#define MA_NO_RESOURCE_MANAGER
#define MA_NO_NODE_GRAPH
#define MA_NO_ENGINE
#include "miniaudio_patched.h"

#include <string.h>
#include <stdio.h>
#include <stdint.h>
#include <stdlib.h>

#if defined(_WIN32)
#define KA_API __declspec(dllexport)
#else
#define KA_API __attribute__((visibility("default")))
#endif

#ifdef _WIN32
extern int ka_wasapi_exclusive_prefer_requested_rate;
#endif

typedef struct {
    uint64_t framesPlayed;      /* frames handed to the device from the ring */
    uint64_t underrunFrames;    /* silence frames inserted while data was expected */
    uint32_t underrunEvents;
    uint32_t ringFill;          /* frames currently buffered */
    uint32_t ringCapacity;
    uint32_t clientSampleRate;  /* rate of the frames in the ring */
    uint32_t deviceSampleRate;  /* rate the device actually runs at */
    int32_t  deviceFormat;      /* ma_format of the device side */
    uint32_t deviceChannels;
    int32_t  exclusive;         /* 1 if the device opened in exclusive mode */
    uint32_t periodFrames;
    uint32_t periods;
    int32_t  running;
    int32_t  rerouted;          /* 1 if the OS moved/lost the stream since last read */
    char     backend[32];
    char     deviceName[256];
} ka_stats;

typedef struct {
    ma_context  context;
    ma_device   device;
    int         deviceOpen;
    ma_pcm_rb   ring;
    uint32_t    channels;
    uint32_t    ringFrames;
    volatile ma_uint64 framesPlayed;
    volatile ma_uint64 underrunFrames;
    volatile ma_uint32 underrunEvents;
    volatile ma_int32  expectData;
    volatile ma_int32  flushRequest;
    volatile ma_int32  rerouted;
    int         s32Out;   /* exclusive mode: hand miniaudio exact s32, never its own f32->int conversion */
    ma_device_info* playbackInfos;
    ma_uint32 playbackCount;
} ka_engine;

static void ka_callback(ma_device* dev, void* out, const void* in, ma_uint32 frameCount)
{
    ka_engine* e = (ka_engine*)dev->pUserData;
    float* dst = (float*)out;
    ma_uint32 done = 0;
    (void)in;

    if (ma_atomic_load_i32(&e->flushRequest)) {
        /* Consumer-side flush keeps the ring single-producer/single-consumer safe. */
        ma_uint32 avail = ma_pcm_rb_available_read(&e->ring);
        ma_pcm_rb_seek_read(&e->ring, avail);
        ma_atomic_exchange_i32(&e->flushRequest, 0);
    }

    while (done < frameCount) {
        ma_uint32 n = frameCount - done;
        void* src;
        if (ma_pcm_rb_acquire_read(&e->ring, &n, &src) != MA_SUCCESS || n == 0) break;
        memcpy(dst + done * e->channels, src, n * e->channels * sizeof(float));
        ma_pcm_rb_commit_read(&e->ring, n);
        done += n;
    }
    if (done < frameCount) {
        memset(dst + done * e->channels, 0, (frameCount - done) * e->channels * sizeof(float));
        if (ma_atomic_load_i32(&e->expectData)) {
            ma_atomic_fetch_add_64(&e->underrunFrames, frameCount - done);
            ma_atomic_fetch_add_32(&e->underrunEvents, 1);
        }
    }
    ma_atomic_fetch_add_64(&e->framesPlayed, done);

    if (e->s32Out) {
        /* Exact scale (2^31): a 16- or 24-bit sample n arrives as n/2^15 or n/2^23 and leaves as n<<16 or n<<8.
           miniaudio then only shifts (s32->s24/s16), so the device gets the source bits unchanged. */
        ma_uint32 k, total = frameCount * e->channels;
        ma_int32* d = (ma_int32*)out;
        for (k = 0; k < total; k++) {
            double x = (double)dst[k] * 2147483648.0;
            d[k] = x >= 2147483647.0 ? 2147483647 : (x <= -2147483648.0 ? (ma_int32)-2147483647 - 1 : (ma_int32)x);
        }
    }
}

static void ka_notification(const ma_device_notification* n)
{
    ka_engine* e = (ka_engine*)n->pDevice->pUserData;
    if (n->type == ma_device_notification_type_rerouted || n->type == ma_device_notification_type_interruption_began) {
        ma_atomic_exchange_i32(&e->rerouted, 1);
    }
}

KA_API ka_engine* ka_create(uint32_t channels, uint32_t ringFrames)
{
    ka_engine* e = (ka_engine*)calloc(1, sizeof(ka_engine));
    if (!e) return NULL;
    if (ma_context_init(NULL, 0, NULL, &e->context) != MA_SUCCESS) { free(e); return NULL; }
    e->channels = channels;
    e->ringFrames = ringFrames;
    if (ma_pcm_rb_init(ma_format_f32, channels, ringFrames, NULL, NULL, &e->ring) != MA_SUCCESS) {
        ma_context_uninit(&e->context); free(e); return NULL;
    }
    ma_context_get_devices(&e->context, &e->playbackInfos, &e->playbackCount, NULL, NULL);
    return e;
}

KA_API void ka_close(ka_engine* e)
{
    if (e->deviceOpen) { ma_device_uninit(&e->device); e->deviceOpen = 0; }
}

KA_API void ka_destroy(ka_engine* e)
{
    if (!e) return;
    ka_close(e);
    ma_pcm_rb_uninit(&e->ring);
    ma_context_uninit(&e->context);
    free(e);
}

KA_API int ka_device_count(ka_engine* e)
{
    ma_context_get_devices(&e->context, &e->playbackInfos, &e->playbackCount, NULL, NULL);
    return (int)e->playbackCount;
}

/* Returns 1 if the device is the OS default, 0 otherwise, -1 on bad index. */
KA_API int ka_device_name(ka_engine* e, int index, char* buf, int len)
{
    if (index < 0 || (ma_uint32)index >= e->playbackCount) return -1;
    snprintf(buf, (size_t)len, "%s", e->playbackInfos[index].name);
    return e->playbackInfos[index].isDefault ? 1 : 0;
}

/*
 * Opens the output. deviceIndex -1 = OS default. sampleRate 0 = device native rate
 * (shared mode: the mixer rate, so Kitara resamples, not miniaudio).
 * The ring keeps its contents across close/open, so a device switch resumes
 * from exactly the next buffered frame.
 */
KA_API int ka_open(ka_engine* e, int deviceIndex, uint32_t sampleRate, int exclusive, uint32_t periodMs, int preferTrackRate)
{
    ma_device_config cfg;
    ma_result r;
    ka_close(e);
#ifdef _WIN32
    ka_wasapi_exclusive_prefer_requested_rate = preferTrackRate;
#else
    (void)preferTrackRate;
#endif
    cfg = ma_device_config_init(ma_device_type_playback);
    e->s32Out = exclusive ? 1 : 0;
    cfg.playback.format   = exclusive ? ma_format_s32 : ma_format_f32;
    cfg.playback.channels = e->channels;
    cfg.playback.shareMode = exclusive ? ma_share_mode_exclusive : ma_share_mode_shared;
    if (deviceIndex >= 0 && (ma_uint32)deviceIndex < e->playbackCount) cfg.playback.pDeviceID = &e->playbackInfos[deviceIndex].id;
    cfg.sampleRate = sampleRate;
    cfg.periodSizeInMilliseconds = periodMs;
    cfg.dataCallback = ka_callback;
    cfg.notificationCallback = ka_notification;
    cfg.pUserData = e;
    cfg.noPreSilencedOutputBuffer = MA_TRUE;
    cfg.noClip = MA_TRUE;
    cfg.wasapi.noAutoConvertSRC = MA_TRUE;   /* never let the Windows mixer resample behind our back */
    cfg.resampling.algorithm = ma_resample_algorithm_linear; /* only used if client and device rates differ */
    r = ma_device_init(&e->context, &cfg, &e->device);
    if (r != MA_SUCCESS) return (int)r;
    e->deviceOpen = 1;
    return (int)ma_device_start(&e->device);
}

KA_API int ka_stop(ka_engine* e) { return e->deviceOpen ? (int)ma_device_stop(&e->device) : 0; }
KA_API int ka_start(ka_engine* e) { return e->deviceOpen ? (int)ma_device_start(&e->device) : -1; }

KA_API uint32_t ka_writable(ka_engine* e) { return ma_pcm_rb_available_write(&e->ring); }

KA_API uint32_t ka_write(ka_engine* e, const float* frames, uint32_t frameCount)
{
    uint32_t written = 0;
    while (written < frameCount) {
        ma_uint32 n = frameCount - written;
        void* dst;
        if (ma_pcm_rb_acquire_write(&e->ring, &n, &dst) != MA_SUCCESS || n == 0) break;
        memcpy(dst, frames + written * e->channels, n * e->channels * sizeof(float));
        ma_pcm_rb_commit_write(&e->ring, n);
        written += n;
    }
    return written;
}

KA_API void ka_set_expect_data(ka_engine* e, int v) { ma_atomic_exchange_i32(&e->expectData, v); }

/* Drops everything buffered (seek/skip). Blocks until the callback has done it,
 * or does it directly when no device is running. */
KA_API void ka_flush(ka_engine* e)
{
    if (!e->deviceOpen || !ma_device_is_started(&e->device)) {
        ma_pcm_rb_reset(&e->ring);
        return;
    }
    ma_atomic_exchange_i32(&e->flushRequest, 1);
    while (ma_atomic_load_i32(&e->flushRequest)) ma_sleep(1);
}

KA_API void ka_get_stats(ka_engine* e, ka_stats* s)
{
    memset(s, 0, sizeof(*s));
    s->framesPlayed   = ma_atomic_load_64(&e->framesPlayed);
    s->underrunFrames = ma_atomic_load_64(&e->underrunFrames);
    s->underrunEvents = ma_atomic_load_32(&e->underrunEvents);
    s->ringFill       = ma_pcm_rb_available_read(&e->ring);
    s->ringCapacity   = e->ringFrames;
    s->rerouted       = ma_atomic_exchange_i32(&e->rerouted, 0);
    snprintf(s->backend, sizeof(s->backend), "%s", ma_get_backend_name(e->context.backend));
    if (e->deviceOpen) {
        s->clientSampleRate = e->device.sampleRate;
        s->deviceSampleRate = e->device.playback.internalSampleRate;
        s->deviceFormat     = (int32_t)e->device.playback.internalFormat;
        s->deviceChannels   = e->device.playback.internalChannels;
        s->exclusive        = e->device.playback.shareMode == ma_share_mode_exclusive;
        s->periodFrames     = e->device.playback.internalPeriodSizeInFrames;
        s->periods          = e->device.playback.internalPeriods;
        s->running          = ma_device_is_started(&e->device);
        snprintf(s->deviceName, sizeof(s->deviceName), "%s", e->device.playback.name);
    }
}

/* ---- macOS only: hog mode + nominal rate, done by Kitara itself around miniaudio ----
 *
 * SAFETY RULES (this code touches real hardware state that outlives the process; a bad rate request once left an
 * HDMI/DisplayPort monitor's audio unable to start until the cable was replugged):
 *  1. Only devices whose transport is built-in or USB may be hogged or have their rate changed. HDMI, DisplayPort,
 *     Bluetooth, AirPlay, Thunderbolt, virtual, aggregate and unknown transports are refused (shared playback is fine).
 *  2. A rate is only requested if the device lists it in kAudioDevicePropertyAvailableNominalSampleRates.
 *  3. The original rate is saved to a recovery file BEFORE the change and restored on every exit path
 *     (ka_mac_restore) and, after SIGKILL/crash, at the next start (ka_mac_recover). Hog mode is released by the OS on
 *     process death, and explicitly by ka_mac_restore.
 *  4. The system default device is never resolved implicitly: callers must pass an explicit device index.
 *  5. If the rate does not settle at the requested value within 3 s, the original rate is put back.
 */
#if defined(__APPLE__)
#include <CoreAudio/CoreAudio.h>
#include <unistd.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static struct { int active; AudioDeviceID dev; Float64 originalRate; int hogged; } ka_mac_saved;

static void ka_mac_state_path(char* out, size_t n)
{
    const char* o = getenv("KITARA_SPIKE_STATE");
    if (o && *o) { snprintf(out, n, "%s", o); return; }
    const char* t = getenv("TMPDIR");
    snprintf(out, n, "%s%skitara-spike-restore.txt", t && *t ? t : "/tmp/", (t && *t && t[strlen(t) - 1] == '/') ? "" : (t && *t ? "/" : ""));
}

static AudioDeviceID ka_mac_device_by_uid(const char* utf8)
{
    AudioDeviceID dev = kAudioObjectUnknown;
    UInt32 size = sizeof(dev);
    CFStringRef uid = CFStringCreateWithCString(NULL, utf8, kCFStringEncodingUTF8);
    if (!uid) return kAudioObjectUnknown;
    AudioObjectPropertyAddress a = { kAudioHardwarePropertyTranslateUIDToDevice, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
    if (AudioObjectGetPropertyData(kAudioObjectSystemObject, &a, sizeof(uid), &uid, &size, &dev) != noErr) dev = kAudioObjectUnknown;
    CFRelease(uid);
    return dev;
}

/* Explicit devices only (rule 4): a negative / out-of-range index never resolves to the system default. */
static AudioDeviceID ka_mac_device(ka_engine* e, int index)
{
    if (index < 0 || (ma_uint32)index >= e->playbackCount) return kAudioObjectUnknown;
    return ka_mac_device_by_uid(e->playbackInfos[index].id.coreaudio);
}

static int ka_mac_uid_of(AudioDeviceID dev, char* out, size_t n)
{
    CFStringRef uid = NULL; UInt32 size = sizeof(uid);
    AudioObjectPropertyAddress a = { kAudioDevicePropertyDeviceUID, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
    if (AudioObjectGetPropertyData(dev, &a, 0, NULL, &size, &uid) != noErr || !uid) return 0;
    int ok = CFStringGetCString(uid, out, (CFIndex)n, kCFStringEncodingUTF8);
    CFRelease(uid);
    return ok;
}

static Float64 ka_mac_rate_of(AudioDeviceID dev)
{
    Float64 r = 0; UInt32 size = sizeof(r);
    AudioObjectPropertyAddress a = { kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
    AudioObjectGetPropertyData(dev, &a, 0, NULL, &size, &r);
    return r;
}

static int ka_mac_rate_listed(AudioDeviceID dev, double rate)
{
    AudioObjectPropertyAddress a = { kAudioDevicePropertyAvailableNominalSampleRates, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
    UInt32 size = 0;
    if (AudioObjectGetPropertyDataSize(dev, &a, 0, NULL, &size) != noErr || size == 0) return 0;
    AudioValueRange* r = (AudioValueRange*)malloc(size);
    int ok = 0;
    if (r && AudioObjectGetPropertyData(dev, &a, 0, NULL, &size, r) == noErr)
        for (UInt32 i = 0; i < size / sizeof(*r); i++) if (rate >= r[i].mMinimum - 0.5 && rate <= r[i].mMaximum + 0.5) { ok = 1; break; }
    free(r);
    return ok;
}

/* Waits (max 3 s) for the nominal rate to settle at `want`. Returns the last rate read. */
static Float64 ka_mac_write_rate(AudioDeviceID dev, Float64 want)
{
    AudioObjectPropertyAddress a = { kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
    Float64 r = want;
    AudioObjectSetPropertyData(dev, &a, 0, NULL, sizeof(r), &r);
    for (int i = 0; i < 60; i++) { ma_sleep(50); r = ka_mac_rate_of(dev); if (r > want - 0.5 && r < want + 0.5) break; }
    return r;
}

/* Returns 1 and the transport's name in `why` if the device may be hogged / re-rated; 0 otherwise (`why` says why). */
KA_API int ka_mac_device_safe(ka_engine* e, int index, char* why, int len)
{
    AudioDeviceID dev = ka_mac_device(e, index);
    if (dev == kAudioObjectUnknown) { snprintf(why, (size_t)len, "no explicit device"); return 0; }
    UInt32 t = 0, size = sizeof(t);
    AudioObjectPropertyAddress a = { kAudioDevicePropertyTransportType, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
    AudioObjectGetPropertyData(dev, &a, 0, NULL, &size, &t);
    const char* name; int ok = 0;
    switch (t) {
        case kAudioDeviceTransportTypeBuiltIn:    name = "built-in"; ok = 1; break;
        case kAudioDeviceTransportTypeUSB:        name = "USB"; ok = 1; break;
        case kAudioDeviceTransportTypeHDMI:       name = "HDMI"; break;
        case kAudioDeviceTransportTypeDisplayPort:name = "DisplayPort"; break;
        case kAudioDeviceTransportTypeBluetooth:
        case kAudioDeviceTransportTypeBluetoothLE:name = "Bluetooth"; break;
        case kAudioDeviceTransportTypeAirPlay:    name = "AirPlay"; break;
        case kAudioDeviceTransportTypeThunderbolt:name = "Thunderbolt"; break;
        case kAudioDeviceTransportTypeVirtual:    name = "virtual"; break;
        case kAudioDeviceTransportTypeAggregate:  name = "aggregate"; break;
        default:                                  name = "unknown transport"; break;
    }
    snprintf(why, (size_t)len, "%s", name);
    return ok;
}

KA_API int ka_mac_rate_supported(ka_engine* e, int index, double rate)
{
    AudioDeviceID dev = ka_mac_device(e, index);
    return dev != kAudioObjectUnknown && ka_mac_rate_listed(dev, rate);
}

KA_API double ka_mac_get_rate(ka_engine* e, int index)
{
    AudioDeviceID dev = ka_mac_device(e, index);
    return dev == kAudioObjectUnknown ? 0 : ka_mac_rate_of(dev);
}

/* Puts everything we changed back. Safe to call any number of times, from any exit path; does not use the engine. */
KA_API void ka_mac_restore(ka_engine* e)
{
    (void)e;
    if (!ka_mac_saved.active) return;
    AudioDeviceID dev = ka_mac_saved.dev;
    if (ka_mac_saved.originalRate > 0 && ka_mac_rate_of(dev) != ka_mac_saved.originalRate && ka_mac_rate_listed(dev, ka_mac_saved.originalRate))
        ka_mac_write_rate(dev, ka_mac_saved.originalRate);
    if (ka_mac_saved.hogged) {
        AudioObjectPropertyAddress h = { kAudioDevicePropertyHogMode, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
        pid_t pid = 0; UInt32 size = sizeof(pid);
        if (AudioObjectGetPropertyData(dev, &h, 0, NULL, &size, &pid) == noErr && pid == getpid()) {
            pid_t none = -1; AudioObjectSetPropertyData(dev, &h, 0, NULL, sizeof(none), &none);
        }
    }
    char path[1024]; ka_mac_state_path(path, sizeof(path)); remove(path);
    memset(&ka_mac_saved, 0, sizeof(ka_mac_saved));
}

/* Call once at start: if a previous run died before restoring (SIGKILL, crash), put its saved rate back. */
KA_API void ka_mac_recover(ka_engine* e)
{
    (void)e;
    char path[1024]; ka_mac_state_path(path, sizeof(path));
    FILE* f = fopen(path, "r");
    if (!f) return;
    char uid[256] = {0}; double rate = 0;
    int got = fscanf(f, "%255[^\n]\n%lf", uid, &rate);
    fclose(f);
    if (got == 2 && rate > 0) {
        AudioDeviceID dev = ka_mac_device_by_uid(uid);
        if (dev != kAudioObjectUnknown && ka_mac_rate_of(dev) != rate && ka_mac_rate_listed(dev, rate)) ka_mac_write_rate(dev, rate);
    }
    remove(path);
}

/* Remembers the device's current rate (and writes the recovery file) the first time we touch a device. 0 = refuse. */
static int ka_mac_begin(AudioDeviceID dev)
{
    if (ka_mac_saved.active) return ka_mac_saved.dev == dev; /* one device per run */
    char uid[256];
    if (!ka_mac_uid_of(dev, uid, sizeof(uid))) return 0;
    char path[1024]; ka_mac_state_path(path, sizeof(path));
    FILE* f = fopen(path, "w");
    if (!f) return 0; /* cannot guarantee recovery, so do not touch the device */
    Float64 cur = ka_mac_rate_of(dev);
    fprintf(f, "%s\n%.0f\n", uid, cur);
    fclose(f);
    ka_mac_saved.active = 1; ka_mac_saved.dev = dev; ka_mac_saved.originalRate = cur; ka_mac_saved.hogged = 0;
    return 1;
}

/* on=1 takes hog mode for this process, on=0 releases it. Returns the hog owner pid afterwards (-1 = free), or:
 * -2 cannot read, -3 set refused, -4 device not allowed (see ka_mac_device_safe), -5 owned by another process (not touched). */
KA_API int ka_mac_hog(ka_engine* e, int index, int on)
{
    AudioDeviceID dev = ka_mac_device(e, index);
    if (dev == kAudioObjectUnknown) return -4;
    AudioObjectPropertyAddress a = { kAudioDevicePropertyHogMode, kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain };
    pid_t pid = 0; UInt32 size = sizeof(pid);
    if (AudioObjectGetPropertyData(dev, &a, 0, NULL, &size, &pid) != noErr) return -2;
    if (!on) { ka_mac_restore(e); AudioObjectGetPropertyData(dev, &a, 0, NULL, &size, &pid); return (int)pid; }
    char why[64];
    if (!ka_mac_device_safe(e, index, why, sizeof(why))) return -4;
    if (pid != -1 && pid != getpid()) return -5;
    if (pid != getpid()) {
        if (!ka_mac_begin(dev)) return -4;
        pid_t want = getpid();
        if (AudioObjectSetPropertyData(dev, &a, 0, NULL, sizeof(want), &want) != noErr) return -3;
        ka_mac_saved.hogged = 1;
        AudioObjectGetPropertyData(dev, &a, 0, NULL, &size, &pid);
    }
    return (int)pid;
}

/* Sets the device's nominal (hardware) sample rate. Returns the rate read back, or a negative code and changes
 * NOTHING: -1 device not allowed, -2 rate not offered by the device, -3 cannot save recovery state.
 * If the rate does not settle, the original is restored and that rate is returned. */
KA_API double ka_mac_set_rate(ka_engine* e, int index, double rate)
{
    AudioDeviceID dev = ka_mac_device(e, index);
    char why[64];
    if (dev == kAudioObjectUnknown || !ka_mac_device_safe(e, index, why, sizeof(why))) return -1;
    if (!(rate > 0)) return ka_mac_rate_of(dev);
    if (!ka_mac_rate_listed(dev, rate)) return -2;
    if (ka_mac_rate_of(dev) == rate) return rate;
    if (!ka_mac_begin(dev)) return -3;
    Float64 r = ka_mac_write_rate(dev, rate);
    if (!(r > rate - 0.5 && r < rate + 0.5)) { ka_mac_write_rate(dev, ka_mac_saved.originalRate); r = ka_mac_rate_of(dev); }
    return r;
}
#endif

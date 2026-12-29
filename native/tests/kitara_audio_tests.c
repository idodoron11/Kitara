/* Kitara native wrapper tests. Runs under CTest (cmake --workflow --preset default).
 * Each test is a function; CHECK records a failure and keeps going. Exit code = failures. */
#include "ka_convert.h"
#include "ka_fade.h"
#include "ka_gain.h"
#include "ka_ring.h"
#include "kitara_audio.h"
#include "miniaudio.h"

#include <stdio.h>
#include <stdlib.h>
#include <math.h>
#include <string.h>

#if defined(_WIN32)
#include <windows.h>
#include <process.h>
typedef HANDLE test_thread;
typedef struct { void (*fn)(void*); void* arg; } thread_start;
static unsigned __stdcall thread_entry(void* p) { thread_start* s = (thread_start*)p; s->fn(s->arg); return 0; }
static test_thread thread_run(thread_start* s) { return (HANDLE)_beginthreadex(NULL, 0, thread_entry, s, 0, NULL); }
static void thread_join(test_thread t) { WaitForSingleObject(t, INFINITE); CloseHandle(t); }
static void yield_now(void) { SwitchToThread(); }
#else
#include <pthread.h>
#include <time.h>
#include <sched.h>
typedef pthread_t test_thread;
typedef struct { void (*fn)(void*); void* arg; } thread_start;
static void* thread_entry(void* p) { thread_start* s = (thread_start*)p; s->fn(s->arg); return NULL; }
static test_thread thread_run(thread_start* s) { pthread_t t; pthread_create(&t, NULL, thread_entry, s); return t; }
static void thread_join(test_thread t) { pthread_join(t, NULL); }
static void yield_now(void) { sched_yield(); }
#endif

enum { SPARE = 4096 }; /* frames a flush brings to a full ring */

static int g_failures = 0;
#define CHECK(cond) do { if (!(cond)) { g_failures++; \
    fprintf(stderr, "%s:%d: CHECK failed: %s\n", __FILE__, __LINE__, #cond); } } while (0)

/* Frame k of a test stream: channel c holds k*channels + c, exact in f32 below 2^24. */
static void fill_sequence(float* dst, uint64_t firstFrame, uint32_t frames, uint32_t channels)
{
    for (uint32_t i = 0; i < frames; i++)
        for (uint32_t c = 0; c < channels; c++)
            dst[i * channels + c] = (float)(((firstFrame + i) * channels + c) % 16777216u);
}

static int is_sequence(const float* src, uint64_t firstFrame, uint32_t frames, uint32_t channels)
{
    for (uint32_t i = 0; i < frames; i++)
        for (uint32_t c = 0; c < channels; c++)
            if (src[i * channels + c] != (float)(((firstFrame + i) * channels + c) % 16777216u)) return 0;
    return 1;
}

static void test_ring_wraps_around_without_losing_or_reordering_frames(void)
{
    ka_ring ring;
    float in[2 * 70], out[2 * 70];
    uint64_t written = 0, read = 0;
    CHECK(ka_ring_init(&ring, 2, 100, SPARE) == 0);

    /* Chunks of 70 into a 100-frame ring: every second write and read straddles the end. */
    for (int round = 0; round < 20; round++) {
        fill_sequence(in, written, 70, 2);
        CHECK(ka_ring_write(&ring, in, 70) == 70);
        written += 70;
        memset(out, 0, sizeof out);
        CHECK(ka_ring_read(&ring, out, 70) == 70);
        CHECK(is_sequence(out, read, 70, 2));
        read += 70;
    }
    ka_ring_uninit(&ring);
}

/* Small deterministic generator so chunk sizes vary but runs are repeatable. */
static uint32_t next_random(uint32_t* state)
{
    *state = *state * 1664525u + 1013904223u;
    return *state >> 8;
}

enum { SPSC_FRAMES = 3000000, SPSC_CHANNELS = 2, SPSC_CAPACITY = 4801 };

typedef struct { ka_ring* ring; } spsc_args;

static void spsc_producer(void* p)
{
    ka_ring* ring = ((spsc_args*)p)->ring;
    static float chunk[SPSC_CHANNELS * 1000];
    uint64_t written = 0;
    uint32_t rng = 1;
    while (written < SPSC_FRAMES) {
        uint32_t want = 1 + next_random(&rng) % 1000;
        if (want > SPSC_FRAMES - written) want = (uint32_t)(SPSC_FRAMES - written);
        fill_sequence(chunk, written, want, SPSC_CHANNELS);
        uint32_t done = 0;
        while (done < want) {
            uint32_t n = ka_ring_write(ring, chunk + done * SPSC_CHANNELS, want - done);
            if (n == 0) yield_now();
            done += n;
        }
        written += want;
    }
}

static void test_ring_is_correct_with_one_producer_and_one_consumer_running_concurrently(void)
{
    ka_ring ring;
    static float chunk[SPSC_CHANNELS * 777];
    uint64_t read = 0;
    uint32_t rng = 7;
    int ordered = 1;
    CHECK(ka_ring_init(&ring, SPSC_CHANNELS, SPSC_CAPACITY, SPARE) == 0);

    spsc_args args = { &ring };
    thread_start start = { spsc_producer, &args };
    test_thread producer = thread_run(&start);
    while (read < SPSC_FRAMES) {
        uint32_t n = ka_ring_read(&ring, chunk, 1 + next_random(&rng) % 777);
        if (n == 0) { yield_now(); continue; }
        if (ordered && !is_sequence(chunk, read, n, SPSC_CHANNELS)) ordered = 0;
        read += n;
    }
    thread_join(producer);

    CHECK(ordered);
    CHECK(read == SPSC_FRAMES);
    CHECK(ka_ring_read(&ring, chunk, 777) == 0);
    ka_ring_uninit(&ring);
}

static void test_flush_drops_exactly_the_frames_written_before_it(void)
{
    ka_ring ring;
    float in[2 * 50], out[2 * 100];
    CHECK(ka_ring_init(&ring, 2, 100, SPARE) == 0);

    fill_sequence(in, 0, 50, 2);
    CHECK(ka_ring_write(&ring, in, 50) == 50);
    ka_ring_flush(&ring, NULL, 0);
    fill_sequence(in, 1000, 30, 2);
    CHECK(ka_ring_write(&ring, in, 30) == 30);

    /* The consumer applies the flush at its next read and sees only the post-flush frames. */
    CHECK(ka_ring_read(&ring, out, 100) == 30);
    CHECK(is_sequence(out, 1000, 30, 2));
    CHECK(ka_ring_writable(&ring) == 100);
    ka_ring_uninit(&ring);
}

static void test_flushed_frames_free_their_space_for_the_frames_after_the_flush(void)
{
    ka_ring ring;
    static float in[2 * 100], out[2 * 100];
    CHECK(ka_ring_init(&ring, 2, 100, SPARE) == 0);

    /* A full ring, then a seek: the refill must not wait for the consumer to apply the flush. */
    fill_sequence(in, 0, 100, 2);
    CHECK(ka_ring_write(&ring, in, 100) == 100);
    CHECK(ka_ring_writable(&ring) == 0);
    ka_ring_flush(&ring, NULL, 0);
    CHECK(ka_ring_writable(&ring) == 100);
    fill_sequence(in, 5000, 100, 2);
    CHECK(ka_ring_write(&ring, in, 100) == 100);

    CHECK(ka_ring_read(&ring, out, 100) == 100);
    CHECK(is_sequence(out, 5000, 100, 2));
    CHECK(ka_ring_read_position(&ring) == 200);
    ka_ring_uninit(&ring);
}

static void test_a_flush_hands_over_its_replacement_even_when_the_ring_is_full(void)
{
    ka_ring ring;
    static float in[2 * 10000], out[2 * 10000];
    CHECK(ka_ring_init(&ring, 2, 10000, SPARE) == 0);
    uint64_t dropped = 0;

    /* Twice, so the second flush also comes before the consumer has applied the first. */
    fill_sequence(in, 0, 10000, 2);
    CHECK(ka_ring_write(&ring, in, 10000) == 10000);
    CHECK(ka_ring_read(&ring, out, 1) == 1);
    CHECK(ka_ring_write(&ring, in, 1) == 1);
    dropped += 10001;
    for (int round = 0; round < 2; round++) {
        fill_sequence(in, 20000, 4096, 2);
        CHECK(ka_ring_flush(&ring, in, 4096) == 4096);
        CHECK(ka_ring_writable(&ring) == 10000 - 4096);
        fill_sequence(in, 20000 + 4096, 10000 - 4096, 2);
        CHECK(ka_ring_write(&ring, in, 10000) == 10000 - 4096);
        if (round == 0) dropped += 10000;
    }

    CHECK(ka_ring_read(&ring, out, 10000) == 10000);
    CHECK(is_sequence(out, 20000, 10000, 2));
    CHECK(ka_ring_read_position(&ring) == dropped + 10000);
    ka_ring_uninit(&ring);
}

enum { AROUND_ROUNDS = 20000, AROUND_CAPACITY = 5000, AROUND_PERIOD = 16, AROUND_READS = 200, AROUND_REPLACED = 4096 };

typedef struct {
    ka_ring* ring;
    _Atomic int started;   /* rounds the consumer has begun to read in */
    _Atomic int stage;     /* minus the round once its ring is full, the round once its flush has returned */
    _Atomic int finished;  /* rounds the consumer has stopped reading in */
    int shortReads;
} around_args;

/* In each round reads small periods from before the flush until after it: fewer frames than the
 * ring holds on either side, so an empty ring is never the reader's own doing. */
static void around_consumer(void* p)
{
    around_args* a = (around_args*)p;
    float period[SPSC_CHANNELS * AROUND_PERIOD];
    for (int round = 1; round <= AROUND_ROUNDS; round++) {
        while (atomic_load(&a->stage) != -round) yield_now();
        for (int i = 0, over = 0; i < AROUND_READS && !over; i++) {
            over = atomic_load(&a->stage) == round; /* then one more read, after it */
            if (ka_ring_read(a->ring, period, AROUND_PERIOD) != AROUND_PERIOD) a->shortReads++;
            atomic_store(&a->started, round);
        }
        atomic_store(&a->finished, round);
    }
}

static void test_a_read_at_any_moment_of_a_flush_with_a_replacement_is_full(void)
{
    ka_ring ring;
    static float frames[SPSC_CHANNELS * AROUND_CAPACITY];
    CHECK(ka_ring_init(&ring, SPSC_CHANNELS, AROUND_CAPACITY, SPARE) == 0);
    around_args args = { &ring, 0, 0, 0, 0 };
    thread_start start = { around_consumer, &args };
    test_thread consumer = thread_run(&start);
    for (int round = 1; round <= AROUND_ROUNDS; round++) {
        ka_ring_write(&ring, frames, AROUND_CAPACITY); /* full */
        atomic_store(&args.stage, -round);
        while (atomic_load(&args.started) != round) yield_now(); /* the flush comes while it reads */
        CHECK(ka_ring_flush(&ring, frames, AROUND_REPLACED) == AROUND_REPLACED);
        atomic_store(&args.stage, round);
        while (atomic_load(&args.finished) != round) yield_now();
    }
    thread_join(consumer);
    CHECK(args.shortReads == 0);
    ka_ring_uninit(&ring);
}

enum { FLUSH_FRAMES = 2000000, FLUSH_SKIP = 1000, FLUSH_CAPACITY = 4801 };

typedef struct { ka_ring* ring; _Atomic int done; uint64_t lastFrame; } flush_args;

/* Writes a counting stream and, every few thousand frames, flushes and jumps ahead, like a seek. */
static void flush_producer(void* p)
{
    flush_args* a = (flush_args*)p;
    static float chunk[SPSC_CHANNELS * 1000];
    uint64_t next = 0, sinceFlush = 0;
    uint32_t rng = 3;
    while (next < FLUSH_FRAMES) {
        uint32_t want = 1 + next_random(&rng) % 1000;
        fill_sequence(chunk, next, want, SPSC_CHANNELS);
        uint32_t done = 0;
        while (done < want) {
            uint32_t n = ka_ring_write(a->ring, chunk + done * SPSC_CHANNELS, want - done);
            if (n == 0) yield_now();
            done += n;
        }
        next += want;
        a->lastFrame = next - 1;
        sinceFlush += want;
        if (sinceFlush > 3000 + next_random(&rng) % 5000 && next + FLUSH_SKIP + 1000 < FLUSH_FRAMES) {
            next += FLUSH_SKIP;
            /* Every other flush brings the frames that follow the jump with it. */
            uint32_t replaced = next_random(&rng) % 2 ? 1 + next_random(&rng) % 1000 : 0;
            fill_sequence(chunk, next, replaced, SPSC_CHANNELS);
            replaced = ka_ring_flush(a->ring, chunk, replaced);
            next += replaced;
            if (replaced) a->lastFrame = next - 1;
            sinceFlush = 0;
        }
    }
    atomic_store(&a->done, 1);
}

static void test_flushes_never_hand_the_consumer_torn_or_stale_frames(void)
{
    ka_ring ring;
    static float chunk[SPSC_CHANNELS * 777];
    uint32_t rng = 11;
    int consecutive = 1, monotonic = 1;
    int64_t last = -1;
    CHECK(ka_ring_init(&ring, SPSC_CHANNELS, FLUSH_CAPACITY, SPARE) == 0);

    flush_args args = { &ring, 0, 0 };
    thread_start start = { flush_producer, &args };
    test_thread producer = thread_run(&start);
    for (;;) {
        int finished = atomic_load(&args.done);
        uint32_t n = ka_ring_read(&ring, chunk, 1 + next_random(&rng) % 777);
        if (n == 0) {
            if (finished) break;
            yield_now();
            continue;
        }
        uint64_t first = (uint64_t)chunk[0] / SPSC_CHANNELS;
        if (!is_sequence(chunk, first, n, SPSC_CHANNELS)) consecutive = 0;
        if ((int64_t)first <= last) monotonic = 0;
        last = (int64_t)(first + n - 1);
    }
    thread_join(producer);

    CHECK(consecutive);
    CHECK(monotonic);
    CHECK(last == (int64_t)args.lastFrame);
    ka_ring_uninit(&ring);
}

static void test_discard_empties_the_ring_while_no_consumer_runs(void)
{
    ka_ring ring;
    float in[2 * 60], out[2 * 100];
    CHECK(ka_ring_init(&ring, 2, 100, SPARE) == 0);
    fill_sequence(in, 0, 60, 2);
    CHECK(ka_ring_write(&ring, in, 60) == 60);
    ka_ring_discard(&ring);
    CHECK(ka_ring_writable(&ring) == 100);
    CHECK(ka_ring_read(&ring, out, 100) == 0);
    ka_ring_uninit(&ring);
}

static void test_read_position_counts_frames_read_and_frames_dropped_by_a_flush(void)
{
    ka_ring ring;
    float in[2 * 80], out[2 * 100];
    CHECK(ka_ring_init(&ring, 2, 100, SPARE) == 0);
    fill_sequence(in, 0, 80, 2);
    CHECK(ka_ring_write(&ring, in, 80) == 80);
    CHECK(ka_ring_read(&ring, out, 30) == 30);
    CHECK(ka_ring_read_position(&ring) == 30);

    /* A flush requested while the consumer runs moves the read position only when applied. */
    ka_ring_flush(&ring, NULL, 0);
    CHECK(ka_ring_read_position(&ring) == 30);
    fill_sequence(in, 500, 10, 2);
    CHECK(ka_ring_write(&ring, in, 10) == 10);
    CHECK(ka_ring_read(&ring, out, 4) == 4);
    CHECK(is_sequence(out, 500, 4, 2));
    /* 80 frames were written before the flush: the post-flush frames start there. */
    CHECK(ka_ring_read_position(&ring) == 80 + 4);
    ka_ring_uninit(&ring);
}

static void test_a_gain_takes_its_target_without_a_lock_and_ramps_across_reads(void)
{
    ka_gain gain;
    float frames[2 * 10];
    ka_gain_init(&gain, 1.0f);
    ka_gain_settle(&gain, 8);
    CHECK(atomic_is_lock_free(&gain.target));

    /* 1 to 0 over 8 frames, read 5 at a time: an eighth less per frame, in both channels. */
    ka_gain_set(&gain, 0.0f);
    for (int i = 0; i < 20; i++) frames[i] = 1.0f;
    ka_gain_apply(&gain, frames, 5, 2);
    ka_gain_apply(&gain, frames + 2 * 5, 5, 2);
    for (int i = 0; i < 10; i++) {
        float expected = i < 8 ? 1.0f - (float)(i + 1) / 8.0f : 0.0f;
        CHECK(frames[i * 2] == expected);
        CHECK(frames[i * 2 + 1] == expected);
    }
}

static void test_a_fade_takes_its_request_without_a_lock_and_ends_in_the_middle_of_a_read(void)
{
    ka_fade fade;
    float frames[2 * 10];
    ka_fade_init(&fade, 8);
    CHECK(atomic_is_lock_free(&fade.request));
    CHECK(atomic_is_lock_free(&fade.heldFor));
    CHECK(ka_fade_begin(&fade, 10) == 10);

    /* The shortest fade, 8 frames, read 5 at a time: an eighth less per frame, in both channels. */
    ka_fade_out(&fade, 0, 1);
    for (int i = 0; i < 20; i++) frames[i] = 1.0f;
    CHECK(ka_fade_begin(&fade, 5) == 5);
    ka_fade_apply(&fade, frames, 5, 2);
    CHECK(!ka_fade_is_out(&fade));
    CHECK(ka_fade_begin(&fade, 5) == 3);
    ka_fade_apply(&fade, frames + 2 * 5, 3, 2);
    for (int i = 0; i < 8; i++) {
        CHECK(frames[i * 2] == 1.0f - (float)(i + 1) / 8.0f);
        CHECK(frames[i * 2 + 1] == frames[i * 2]);
    }
    CHECK(ka_fade_is_out(&fade));
    CHECK(ka_fade_begin(&fade, 5) == 0);
}

enum { CONVERT_SAMPLES = 1 << 16 };

static void test_f32_to_s32_keeps_every_24_bit_sample_through_an_s24_device_format(void)
{
    static float f[CONVERT_SAMPLES];
    static int32_t s32[CONVERT_SAMPLES];
    static uint8_t s24[CONVERT_SAMPLES * 3];
    int changed = 0;
    /* 65,536 values spread over the whole 24-bit range, including both ends. */
    for (int i = 0; i < CONVERT_SAMPLES; i++) {
        int n = (i - CONVERT_SAMPLES / 2) * 127 + 3;
        if (i == 0) n = -8388608;
        if (i == CONVERT_SAMPLES - 1) n = 8388607;
        f[i] = (float)(n / 8388608.0);
    }
    ka_f32_to_s32_exact(s32, f, CONVERT_SAMPLES);
    ma_pcm_s32_to_s24(s24, s32, CONVERT_SAMPLES, ma_dither_mode_none);
    for (int i = 0; i < CONVERT_SAMPLES; i++) {
        int n = (int)lrint(f[i] * 8388608.0);
        int32_t v = (int32_t)((uint32_t)s24[i * 3] | ((uint32_t)s24[i * 3 + 1] << 8) | ((uint32_t)s24[i * 3 + 2] << 16));
        if (v & 0x800000) v -= 0x1000000;
        if (v != n || s32[i] != (int32_t)((uint32_t)n << 8)) changed++;
    }
    CHECK(changed == 0);
}

static void test_f32_to_s32_keeps_every_16_bit_sample_through_an_s16_device_format(void)
{
    static float f[CONVERT_SAMPLES];
    static int32_t s32[CONVERT_SAMPLES];
    static int16_t s16[CONVERT_SAMPLES];
    int changed = 0;
    for (int i = 0; i < CONVERT_SAMPLES; i++) f[i] = (float)((i - CONVERT_SAMPLES / 2) / 32768.0);
    ka_f32_to_s32_exact(s32, f, CONVERT_SAMPLES);
    ma_pcm_s32_to_s16(s16, s32, CONVERT_SAMPLES, ma_dither_mode_none);
    for (int i = 0; i < CONVERT_SAMPLES; i++)
        if (s16[i] != i - CONVERT_SAMPLES / 2) changed++;
    CHECK(changed == 0);
}

static void test_f32_to_s32_clamps_full_scale_and_beyond(void)
{
    float f[4] = { 1.0f, 1.5f, -1.0f, -1.5f };
    int32_t s[4];
    ka_f32_to_s32_exact(s, f, 4);
    CHECK(s[0] == INT32_MAX);
    CHECK(s[1] == INT32_MAX);
    CHECK(s[2] == INT32_MIN);
    CHECK(s[3] == INT32_MIN);
}

static double now_seconds(void)
{
#if defined(_WIN32)
    LARGE_INTEGER f, c;
    QueryPerformanceFrequency(&f);
    QueryPerformanceCounter(&c);
    return (double)c.QuadPart / (double)f.QuadPart;
#else
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return ts.tv_sec + ts.tv_nsec / 1e9;
#endif
}

static void test_capture_output_hands_back_the_frames_written_and_counts_them(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    static float in[2 * 1000], back[2 * 1000];
    CHECK(ka_output_create(KA_BACKEND_CAPTURE, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 44100, &rate) == KA_OK);
    CHECK(rate == 44100);
    CHECK(ka_output_writable(out, 0) == 44100); /* about 1 s of ring */
    CHECK(ka_output_start(out) == KA_OK);

    fill_sequence(in, 0, 1000, 2);
    CHECK(ka_output_write(out, 0, in, 1000) == 1000);
    CHECK(ka_output_capture_drain(out, back, 600) == 600);
    CHECK(ka_output_capture_drain(out, back + 2 * 600, 1000) == 400);
    CHECK(is_sequence(back, 0, 1000, 2));
    CHECK(ka_output_frames_consumed(out) == 1000);

    ka_output_destroy(out);
}

static void test_capture_output_drains_much_faster_than_real_time(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    static float chunk[2 * 4800];
    uint64_t drained = 0;
    int ordered = 1;
    CHECK(ka_output_create(KA_BACKEND_CAPTURE, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 0, &rate) == KA_OK);
    CHECK(rate == 48000);
    CHECK(ka_output_start(out) == KA_OK);

    double t0 = now_seconds();
    for (uint64_t written = 0; written < 60ull * 48000; written += 4800) { /* one minute of audio */
        fill_sequence(chunk, written, 4800, 2);
        CHECK(ka_output_write(out, 0, chunk, 4800) == 4800);
        uint32_t n = ka_output_capture_drain(out, chunk, 4800);
        if (!is_sequence(chunk, drained, n, 2)) ordered = 0;
        drained += n;
    }
    double elapsed = now_seconds() - t0;

    CHECK(ordered);
    CHECK(drained == 60ull * 48000);
    CHECK(ka_output_frames_consumed(out) == 60ull * 48000);
    CHECK(elapsed < 6.0); /* at least 10x real time even on a slow shared runner */
    ka_output_destroy(out);
}

static void test_stopped_capture_output_hands_back_nothing_and_flush_empties_it(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    static float in[2 * 100], back[2 * 100];
    CHECK(ka_output_create(KA_BACKEND_CAPTURE, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 48000, &rate) == KA_OK);
    fill_sequence(in, 0, 100, 2);
    CHECK(ka_output_write(out, 0, in, 100) == 100);
    CHECK(ka_output_capture_drain(out, back, 100) == 0); /* not started */
    ka_output_flush(out, 0, NULL, 0);
    CHECK(ka_output_writable(out, 0) == 48000);
    CHECK(ka_output_start(out) == KA_OK);
    CHECK(ka_output_capture_drain(out, back, 100) == 0);

    /* Flush while running: frames written after the flush survive. */
    CHECK(ka_output_write(out, 0, in, 50) == 50);
    ka_output_flush(out, 0, NULL, 0);
    fill_sequence(in, 500, 20, 2);
    CHECK(ka_output_write(out, 0, in, 20) == 20);
    CHECK(ka_output_capture_drain(out, back, 100) == 20);
    CHECK(is_sequence(back, 500, 20, 2));
    CHECK(ka_output_frames_consumed(out) == 20);
    ka_output_destroy(out);
}

static void sleep_ms(int ms)
{
#if defined(_WIN32)
    Sleep((DWORD)ms);
#else
    struct timespec ts = { ms / 1000, (ms % 1000) * 1000000L };
    nanosleep(&ts, NULL);
#endif
}

/* Waits up to 5 s for the null device's thread to consume at least `frames` frames. */
static int wait_consumed(ka_output* out, uint64_t frames)
{
    for (int i = 0; i < 500; i++) {
        if (ka_output_frames_consumed(out) >= frames) return 1;
        sleep_ms(10);
    }
    return 0;
}

static void test_null_backend_opens_starts_stops_closes_and_reopens(void)
{
    ka_output* out = NULL;
    static float tone[2 * 4800];
    fill_sequence(tone, 0, 4800, 2);
    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
    for (int round = 0; round < 2; round++) {
        uint32_t rate = 0;
        CHECK(ka_output_open(out, 2, 0, &rate) == KA_OK);
        CHECK(rate > 0);
        CHECK(ka_output_frames_consumed(out) == 0);
        CHECK(ka_output_write(out, 0, tone, 4800) == 4800);
        CHECK(ka_output_start(out) == KA_OK);
        CHECK(wait_consumed(out, 4800));
        CHECK(ka_output_frames_consumed(out) == 4800); /* silence padding is not counted */
        CHECK(ka_output_stop(out) == KA_OK);
        uint64_t atStop = ka_output_frames_consumed(out);
        CHECK(ka_output_write(out, 0, tone, 4800) == 4800);
        sleep_ms(50);
        CHECK(ka_output_frames_consumed(out) == atStop); /* nothing is consumed while stopped */
        ka_output_close(out);
    }
    ka_output_destroy(out);
}

static void test_null_backend_refuses_a_rate_other_than_the_devices(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 0, &rate) == KA_OK);
    uint32_t other = rate == 44100 ? 48000 : 44100;
    CHECK(ka_output_open(out, 2, other, &rate) == KA_ERROR_FORMAT_UNSUPPORTED);
    CHECK(ka_output_start(out) == KA_ERROR_NOT_OPEN);
    ka_output_destroy(out);
}

static void test_null_backend_counts_underruns_only_while_frames_are_expected(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    static float tone[2 * 480];
    fill_sequence(tone, 0, 480, 2);
    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);

    /* Started before anything was written: silence, but nothing was expected yet. */
    CHECK(ka_output_open(out, 2, 0, &rate) == KA_OK);
    CHECK(ka_output_start(out) == KA_OK);
    sleep_ms(100);
    CHECK(ka_output_underrun_frames(out) == 0);

    /* A write, then the ring runs dry: the silence that follows is an underrun. */
    CHECK(ka_output_write(out, 0, tone, 480) == 480);
    CHECK(wait_consumed(out, 480));
    sleep_ms(100);
    CHECK(ka_output_underrun_frames(out) > 0);

    /* Reopening resets the count; after end of stream the trailing silence is not an underrun. */
    CHECK(ka_output_open(out, 2, 0, &rate) == KA_OK);
    CHECK(ka_output_underrun_frames(out) == 0);
    CHECK(ka_output_write(out, 0, tone, 480) == 480);
    ka_output_end_of_stream(out, 0, 1);
    CHECK(ka_output_start(out) == KA_OK);
    CHECK(wait_consumed(out, 480));
    sleep_ms(100);
    CHECK(ka_output_underrun_frames(out) == 0);
    ka_output_destroy(out);
}

static void test_null_backend_refills_at_once_after_a_flush_and_counts_a_flush_gap_as_an_underrun(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    static float tone[2 * 192000];
    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 0, &rate) == KA_OK);
    CHECK(rate <= 192000);
    fill_sequence(tone, 0, rate, 2);

    /* Playing from a full ring, a flush frees the whole ring for the refill straight away. */
    CHECK(ka_output_write(out, 0, tone, rate) == rate);
    CHECK(ka_output_start(out) == KA_OK);
    CHECK(wait_consumed(out, 480));
    uint64_t underrunBefore = ka_output_underrun_frames(out);
    double flushedAt = now_seconds();
    ka_output_flush(out, 0, NULL, 0);
    CHECK(ka_output_writable(out, 0) == rate);
    CHECK(ka_output_write(out, 0, tone, rate) == rate);
    double refilledAt = now_seconds();
    sleep_ms(100);
    /* Only the time between the flush and the refill can starve, plus the device periods read in
     * it (two of miniaudio's default 10 ms). A descheduled test thread stretches that time, so the
     * bound follows the clock. The old ring refused the write until the consumer's next read, so
     * the whole 100 ms sleep starved. */
    uint64_t gapFrames = (uint64_t)((refilledAt - flushedAt) * rate) + 1;
    CHECK(ka_output_underrun_frames(out) - underrunBefore <= gapFrames + rate / 50);

    /* A flush that nothing refills leaves the device starving: that silence is an underrun. */
    ka_output_flush(out, 0, NULL, 0);
    sleep_ms(100);
    CHECK(ka_output_underrun_frames(out) > 0);
    ka_output_destroy(out);
}

/* A running capture output with the sequence from 0 in deck 0 and that from 5000 in deck 1. */
static ka_output* two_decks(uint32_t first, uint32_t second)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    static float in[2 * 1000];
    CHECK(ka_output_create(KA_BACKEND_CAPTURE, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 48000, &rate) == KA_OK);
    fill_sequence(in, 0, first, 2);
    CHECK(ka_output_write(out, 0, in, first) == first);
    fill_sequence(in, 5000, second, 2);
    CHECK(ka_output_write(out, 1, in, second) == second);
    CHECK(ka_output_start(out) == KA_OK);
    return out;
}

static void test_a_join_goes_from_the_last_frame_of_one_deck_to_the_first_of_the_other_within_a_read(void)
{
    float back[2 * 300];
    ka_output* out = two_decks(100, 200);
    ka_output_end_of_stream(out, 0, 1);
    ka_output_set_join(out, 1);
    CHECK(ka_output_playing_deck(out) == 0);
    CHECK(ka_output_capture_drain(out, back, 300) == 300);
    CHECK(is_sequence(back, 0, 100, 2));
    CHECK(is_sequence(back + 2 * 100, 5000, 200, 2));
    CHECK(ka_output_playing_deck(out) == 1);
    CHECK(ka_output_read_position(out, 0) == 100);
    CHECK(ka_output_read_position(out, 1) == 200);
    /* It joined once: the end of the second deck leads nowhere. */
    ka_output_end_of_stream(out, 1, 1);
    CHECK(ka_output_capture_drain(out, back, 300) == 0);
    CHECK(ka_output_playing_deck(out) == 1);
    ka_output_destroy(out);
}

static void test_a_deck_does_not_join_before_its_stream_is_complete_nor_when_the_join_was_taken_back(void)
{
    float back[2 * 300];
    ka_output* out = two_decks(100, 200);
    ka_output_set_join(out, 1);
    CHECK(ka_output_capture_drain(out, back, 300) == 100); /* more may follow */
    ka_output_end_of_stream(out, 0, 0);                    /* it only breaks off */
    CHECK(ka_output_capture_drain(out, back, 300) == 0);
    ka_output_end_of_stream(out, 0, 1);
    ka_output_set_join(out, 0);
    CHECK(ka_output_capture_drain(out, back, 300) == 0);
    CHECK(ka_output_playing_deck(out) == 0);
    /* Asked for again after the end, it joins with the next read. */
    ka_output_set_join(out, 1);
    CHECK(ka_output_capture_drain(out, back, 300) == 200);
    CHECK(is_sequence(back, 5000, 200, 2));
    ka_output_destroy(out);
}

static void test_a_flush_takes_the_end_of_the_stream_back(void)
{
    float in[2 * 50], back[2 * 300];
    ka_output* out = two_decks(100, 200);
    ka_output_end_of_stream(out, 0, 1);
    ka_output_set_join(out, 1);
    fill_sequence(in, 700, 50, 2);
    CHECK(ka_output_flush(out, 0, in, 50) == 50);
    CHECK(ka_output_capture_drain(out, back, 300) == 50); /* the new place, and no join after it yet */
    CHECK(is_sequence(back, 700, 50, 2));
    CHECK(ka_output_playing_deck(out) == 0);
    ka_output_destroy(out);
}

static void test_a_held_output_does_not_join(void)
{
    float back[2 * 300];
    ka_output* out = two_decks(240, 200);
    ka_output_end_of_stream(out, 0, 1);
    ka_output_set_join(out, 1);
    ka_output_fade_out(out, 0); /* 240 frames: silent exactly at the end of the deck */
    CHECK(ka_output_capture_drain(out, back, 300) == 240);
    CHECK(ka_output_capture_drain(out, back, 300) == 0);
    CHECK(ka_output_playing_deck(out) == 0);
    ka_output_fade_in(out, 0);
    CHECK(ka_output_capture_drain(out, back, 300) == 200);
    CHECK(is_sequence(back, 5000, 200, 2));
    ka_output_destroy(out);
}

static void test_a_switch_leaves_the_rest_of_the_other_deck_unplayed(void)
{
    float in[2 * 10], back[2 * 300];
    ka_output* out = two_decks(100, 200);
    ka_output_set_join(out, 1);
    CHECK(ka_output_capture_drain(out, back, 30) == 30);
    ka_output_play_deck(out, 1);
    CHECK(ka_output_playing_deck(out) == 1);
    CHECK(ka_output_capture_drain(out, back, 100) == 100);
    CHECK(is_sequence(back, 5000, 100, 2));
    /* The deck that is free now takes another stream, and what is left in it never plays. */
    fill_sequence(in, 9000, 10, 2);
    CHECK(ka_output_flush(out, 0, in, 10) == 10);
    ka_output_end_of_stream(out, 1, 1);
    ka_output_set_join(out, 1);
    CHECK(ka_output_capture_drain(out, back, 300) == 110);
    CHECK(is_sequence(back, 5100, 100, 2));
    CHECK(is_sequence(back + 2 * 100, 9000, 10, 2));
    ka_output_destroy(out);
}

enum { JOIN_ROUNDS = 3000, JOIN_FRAMES = 500 };

typedef struct { ka_output* out; _Atomic int done; int ordered; uint64_t next; } join_args;

static void join_consumer(void* p)
{
    join_args* a = (join_args*)p;
    static float chunk[2 * 777];
    uint32_t rng = 5;
    for (;;) {
        int finished = atomic_load(&a->done);
        uint32_t n = ka_output_capture_drain(a->out, chunk, 1 + next_random(&rng) % 777);
        if (n == 0 && finished) return;
        if (n == 0) { yield_now(); continue; }
        if (!is_sequence(chunk, a->next, n, 2)) a->ordered = 0;
        a->next += n;
    }
}

/* Streams that follow each other, each in the deck that is free, while another thread plays: no
 * frame is lost, doubled or out of place, however the joins fall, also when they are taken back. */
static void test_joins_lose_no_frame_while_the_output_runs(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    static float in[2 * JOIN_FRAMES];
    CHECK(ka_output_create(KA_BACKEND_CAPTURE, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 48000, &rate) == KA_OK);
    CHECK(ka_output_start(out) == KA_OK);
    fill_sequence(in, 0, JOIN_FRAMES, 2);
    ka_output_flush(out, 0, in, JOIN_FRAMES);
    join_args args = { out, 0, 1, 0 };
    thread_start start = { join_consumer, &args };
    test_thread consumer = thread_run(&start);
    int playing = 0;
    for (int round = 1; round < JOIN_ROUNDS; round++) {
        int other = !playing;
        fill_sequence(in, (uint64_t)round * JOIN_FRAMES, JOIN_FRAMES, 2);
        CHECK(ka_output_flush(out, other, in, JOIN_FRAMES) == JOIN_FRAMES);
        ka_output_set_join(out, 1);
        ka_output_end_of_stream(out, playing, 1);
        if (round % 3 == 0 && ka_output_set_join(out, 0) == playing) {
            yield_now();
            CHECK(ka_output_playing_deck(out) == playing); /* it was in time, so it stays */
            ka_output_set_join(out, 1);
        }
        while (ka_output_playing_deck(out) == playing) yield_now();
        playing = other;
    }
    atomic_store(&args.done, 1);
    thread_join(consumer);
    CHECK(args.ordered);
    CHECK(args.next == (uint64_t)JOIN_ROUNDS * JOIN_FRAMES);
    ka_output_destroy(out);
}

static void test_a_flush_brings_100_ms_to_a_full_deck_at_any_rate(void)
{
    static float in[2 * 192000];
    ka_output* out = NULL;
    uint32_t rate = 0;
    CHECK(ka_output_create(KA_BACKEND_CAPTURE, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 192000, &rate) == KA_OK);
    CHECK(ka_output_start(out) == KA_OK);
    CHECK(ka_output_write(out, 0, in, 192000) == 192000);
    CHECK(ka_output_flush(out, 0, in, 19200) == 19200);
    ka_output_destroy(out);
}

static void test_events_reach_the_waiting_thread_with_their_message(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    char message[64];
    CHECK(ka_output_create(KA_BACKEND_CAPTURE, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 48000, &rate) == KA_OK);
    CHECK(ka_output_start(out) == KA_OK);
    CHECK(ka_output_capture_raise(out, KA_EVENT_DEVICE_LOST, "gone") == KA_OK);
    CHECK(ka_output_wait_events(out) == KA_EVENT_DEVICE_LOST);
    CHECK(ka_output_error_message(out, message, sizeof message) == 4);
    CHECK(strcmp(message, "gone") == 0);
    ka_output_wake(out);
    CHECK(ka_output_wait_events(out) == KA_EVENT_WAKE);
    ka_output_destroy(out);
}

int main(void)
{
    test_ring_wraps_around_without_losing_or_reordering_frames();
    test_ring_is_correct_with_one_producer_and_one_consumer_running_concurrently();
    test_flush_drops_exactly_the_frames_written_before_it();
    test_read_position_counts_frames_read_and_frames_dropped_by_a_flush();
    test_flushed_frames_free_their_space_for_the_frames_after_the_flush();
    test_a_flush_hands_over_its_replacement_even_when_the_ring_is_full();
    test_a_read_at_any_moment_of_a_flush_with_a_replacement_is_full();
    test_flushes_never_hand_the_consumer_torn_or_stale_frames();
    test_discard_empties_the_ring_while_no_consumer_runs();
    test_a_gain_takes_its_target_without_a_lock_and_ramps_across_reads();
    test_a_fade_takes_its_request_without_a_lock_and_ends_in_the_middle_of_a_read();
    test_f32_to_s32_keeps_every_24_bit_sample_through_an_s24_device_format();
    test_f32_to_s32_keeps_every_16_bit_sample_through_an_s16_device_format();
    test_f32_to_s32_clamps_full_scale_and_beyond();
    test_capture_output_hands_back_the_frames_written_and_counts_them();
    test_capture_output_drains_much_faster_than_real_time();
    test_stopped_capture_output_hands_back_nothing_and_flush_empties_it();
    test_null_backend_opens_starts_stops_closes_and_reopens();
    test_null_backend_refuses_a_rate_other_than_the_devices();
    test_null_backend_counts_underruns_only_while_frames_are_expected();
    test_null_backend_refills_at_once_after_a_flush_and_counts_a_flush_gap_as_an_underrun();
    test_a_join_goes_from_the_last_frame_of_one_deck_to_the_first_of_the_other_within_a_read();
    test_a_deck_does_not_join_before_its_stream_is_complete_nor_when_the_join_was_taken_back();
    test_a_flush_takes_the_end_of_the_stream_back();
    test_a_held_output_does_not_join();
    test_a_switch_leaves_the_rest_of_the_other_deck_unplayed();
    test_joins_lose_no_frame_while_the_output_runs();
    test_a_flush_brings_100_ms_to_a_full_deck_at_any_rate();
    test_events_reach_the_waiting_thread_with_their_message();
    if (g_failures) fprintf(stderr, "%d check(s) failed\n", g_failures);
    else printf("all native tests passed\n");
    return g_failures ? 1 : 0;
}

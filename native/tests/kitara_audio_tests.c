/* Kitara native wrapper tests. Runs under CTest (cmake --workflow --preset default).
 * Each test is a function; CHECK records a failure and keeps going. Exit code = failures. */
#include "ka_convert.h"
#include "ka_equaliser.h"
#include "ka_fade.h"
#include "ka_gain.h"
#include "ka_output.h"
#include "ka_ring.h"
#include "kitara_audio.h"
#include "miniaudio.h"
#include "ring_with_steps.h"

#include <stdio.h>
#include <stdlib.h>
#include <math.h>
#include <string.h>

#if defined(_WIN32)
#define COBJMACROS
#include <windows.h>
#include <audioclient.h>
#include <mmdeviceapi.h>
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

/* ------------------------------------------------ a longer ring */

static void test_a_ring_changes_its_length_without_losing_a_frame(void)
{
    ka_ring ring;
    static float in[2 * 1000], out[2 * 1000];
    CHECK(ka_ring_init(&ring, 2, 100, 10) == 0);
    fill_sequence(in, 0, 180, 2);
    CHECK(ka_ring_write(&ring, in, 80) == 80);
    CHECK(ka_ring_read(&ring, out, 80) == 80);
    CHECK(ka_ring_write(&ring, in + 2 * 80, 100) == 100); /* it is full, and what it holds runs past its end */

    CHECK(ka_ring_resize(&ring, 1000) == 1);
    CHECK(ka_ring_writable(&ring) == 900);
    fill_sequence(in, 180, 900, 2);
    CHECK(ka_ring_write(&ring, in, 1000) == 900);
    CHECK(ka_ring_read(&ring, out, 50) == 50);
    CHECK(is_sequence(out, 80, 50, 2));
    CHECK(ka_ring_read_position(&ring) == 130);

    CHECK(ka_ring_resize(&ring, 100) == 0); /* it holds more than that: from here on it only gets emptier */
    CHECK(ka_ring_writable(&ring) == 0);
    CHECK(ka_ring_write(&ring, in, 1) == 0);
    CHECK(ka_ring_read(&ring, out, 850) == 850);
    CHECK(is_sequence(out, 130, 850, 2));
    CHECK(ka_ring_writable(&ring) == 0);
    CHECK(ka_ring_resize(&ring, 100) == 1);
    CHECK(ka_ring_read(&ring, out, 1000) == 100);
    CHECK(is_sequence(out, 980, 100, 2));
    CHECK(ka_ring_writable(&ring) == 100);
    ka_ring_uninit(&ring);
}

static void test_a_full_ring_that_is_to_be_shorter_still_takes_a_flush(void)
{
    ka_ring ring;
    static float in[2 * 1000], out[2 * 1000];
    CHECK(ka_ring_init(&ring, 2, 1000, 10) == 0);
    fill_sequence(in, 0, 1000, 2);
    CHECK(ka_ring_write(&ring, in, 1000) == 1000);
    CHECK(ka_ring_resize(&ring, 100) == 0);
    fill_sequence(in, 5000, 10, 2);
    CHECK(ka_ring_flush(&ring, in, 10) == 10);
    CHECK(ka_ring_resize(&ring, 100) == 1); /* what was dropped takes no room */
    CHECK(ka_ring_writable(&ring) == 90);
    CHECK(ka_ring_read(&ring, out, 1000) == 10);
    CHECK(is_sequence(out, 5000, 10, 2));
    ka_ring_uninit(&ring);
}

static void resizing_producer(void* p)
{
    ka_ring* ring = ((spsc_args*)p)->ring;
    static float chunk[SPSC_CHANNELS * 1000];
    uint32_t rng = 3;
    for (uint64_t written = 0; written < SPSC_FRAMES;) {
        uint32_t want = 1 + next_random(&rng) % 1000;
        if (want > SPSC_FRAMES - written) want = (uint32_t)(SPSC_FRAMES - written);
        fill_sequence(chunk, written, want, SPSC_CHANNELS);
        ka_ring_resize(ring, 1000 + next_random(&rng) % 9000);
        for (uint32_t done = 0; done < want;) {
            uint32_t n = ka_ring_write(ring, chunk + done * SPSC_CHANNELS, want - done);
            if (n == 0) yield_now();
            done += n;
        }
        written += want;
    }
}

static void test_a_ring_changes_its_length_while_it_is_read(void)
{
    ka_ring ring;
    static float chunk[SPSC_CHANNELS * 777];
    uint64_t read = 0;
    uint32_t rng = 7;
    int ordered = 1;
    CHECK(ka_ring_init(&ring, SPSC_CHANNELS, SPSC_CAPACITY, 480) == 0);
    spsc_args args = { &ring };
    thread_start start = { resizing_producer, &args };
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

/* ka_ring_flush lets the new frames be read before it drops the old ones, so that no read finds the
 * ring empty. Here a read comes exactly in between. */
typedef struct { ka_ring* ring; uint32_t want; uint32_t got; float frames[2 * 15]; } between_read;

static void read_between(void* p)
{
    between_read* read = (between_read*)p;
    read->got = stepped_read(read->ring, read->frames, read->want);
}

static void test_a_read_during_a_flush_gives_the_old_frames_to_the_last_and_goes_on_with_the_new(void)
{
    /* One that goes past the last old frame, and one that ends before it. */
    for (uint32_t want = 15; want > 0; want = want == 15 ? 4 : 0) {
        ka_ring ring;
        float in[2 * 20], out[2 * 20];
        between_read during = { &ring, want, 0, { 0 } };
        CHECK(stepped_init(&ring, 2, 100, SPARE) == 0);
        fill_sequence(in, 0, 10, 2);
        CHECK(stepped_write(&ring, in, 10) == 10);

        fill_sequence(in, 1000, 20, 2);
        CHECK(stepped_flush_with(&ring, in, 20, read_between, &during) == 20);

        uint32_t old = want < 10 ? want : 10, brought = want - old;
        CHECK(during.got == want);
        CHECK(is_sequence(during.frames, 0, old, 2));
        CHECK(is_sequence(during.frames + 2 * old, 1000, brought, 2));
        /* From then on only what is left of the new ones. */
        CHECK(stepped_read(&ring, out, 20) == 20 - brought);
        CHECK(is_sequence(out, 1000 + brought, 20 - brought, 2));
        stepped_uninit(&ring);
    }
}

static void test_a_resize_frees_the_old_memory_only_after_the_read_that_uses_it(void)
{
    ka_ring ring;
    float in[2 * 20], out[2 * 20];
    int freedInRead = 1;
    CHECK(stepped_init(&ring, 2, 100, SPARE) == 0);
    fill_sequence(in, 0, 20, 2);
    CHECK(stepped_write(&ring, in, 20) == 20);

    CHECK(stepped_resize_during_read(&ring, 500, &freedInRead) == 1);

    CHECK(!freedInRead);
    CHECK(stepped_read(&ring, out, 20) == 20);
    CHECK(is_sequence(out, 0, 20, 2));
    stepped_uninit(&ring);
}

enum { FLUSH_FRAMES = 2000000, FLUSH_SKIP = 1000, FLUSH_CAPACITY = 4801, FLUSH_MOST = FLUSH_FRAMES / 3000 + 1 };

/* Where the stream leaves out frames: the last one before that, and the first one after it. */
typedef struct { uint64_t last, first; } stream_jump;

typedef struct { stream_jump at; int brought; } flush_record; /* brought: the flush came with frames */

typedef struct { ka_ring* ring; _Atomic int done; uint64_t lastFrame; flush_record flushes[FLUSH_MOST]; int flushCount; } flush_args;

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
            flush_record* flush = &a->flushes[a->flushCount++];
            flush->at.last = next - 1;
            next += FLUSH_SKIP;
            flush->at.first = next;
            /* Every other flush brings the frames that follow the jump with it. */
            uint32_t replaced = next_random(&rng) % 2 ? 1 + next_random(&rng) % 1000 : 0;
            fill_sequence(chunk, next, replaced, SPSC_CHANNELS);
            replaced = ka_ring_flush(a->ring, chunk, replaced);
            flush->brought = replaced > 0;
            next += replaced;
            if (replaced) a->lastFrame = next - 1;
            sinceFlush = 0;
        }
    }
    atomic_store(&a->done, 1);
}

/* How many frames from the start of src follow each other, each of them whole; 0 if the first is torn. */
static uint32_t run_length(const float* src, uint32_t frames, uint32_t channels)
{
    uint64_t first = (uint64_t)src[0] / channels;
    uint32_t n = 0;
    while (n < frames && is_sequence(src + (size_t)n * channels, first + n, 1, channels)) n++;
    return n;
}

/* Within a read the stream may jump only over what a flush that brought frames dropped. */
static int is_met_within_a_read(const flush_args* a, stream_jump jump)
{
    for (int i = 0; i < a->flushCount; i++)
        if (a->flushes[i].brought && a->flushes[i].at.last == jump.last && a->flushes[i].at.first == jump.first) return 1;
    return 0;
}

/* From one read to the next a flush, with or without frames, also drops what was not read yet. */
static int is_met_between_reads(const flush_args* a, stream_jump jump)
{
    for (int i = 0; i < a->flushCount; i++)
        if (a->flushes[i].at.first == jump.first && a->flushes[i].at.last >= jump.last) return 1;
    return 0;
}

static void test_flushes_never_hand_the_consumer_torn_or_stale_frames(void)
{
    ka_ring ring;
    static float chunk[SPSC_CHANNELS * 777];
    static flush_args args;
    static stream_jump within[FLUSH_MOST], between[FLUSH_MOST];
    int withinCount = 0, betweenCount = 0;
    uint32_t rng = 11;
    int whole = 1, atMostOne = 1, forward = 1, few = 1;
    int64_t last = -1;
    CHECK(ka_ring_init(&ring, SPSC_CHANNELS, FLUSH_CAPACITY, SPARE) == 0);

    args.ring = &ring;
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
        int runs = 0;
        for (uint32_t at = 0; at < n; runs++) {
            const float* run = chunk + (size_t)at * SPSC_CHANNELS;
            uint32_t length = run_length(run, n - at, SPSC_CHANNELS);
            if (length == 0) { whole = 0; break; }
            int64_t first = (int64_t)run[0] / SPSC_CHANNELS;
            if (first <= last) forward = 0;
            else if (first != last + 1) {
                stream_jump jump = { last < 0 ? 0 : (uint64_t)last, (uint64_t)first };
                if ((at ? withinCount : betweenCount) == FLUSH_MOST) few = 0;
                else if (at) within[withinCount++] = jump;
                else between[betweenCount++] = jump;
            }
            last = first + length - 1;
            at += length;
        }
        if (runs > 2) atMostOne = 0;
    }
    thread_join(producer);

    CHECK(whole);
    CHECK(atMostOne);
    CHECK(forward);
    CHECK(few);
    int met = 1;
    for (int i = 0; i < withinCount; i++) met &= is_met_within_a_read(&args, within[i]);
    CHECK(met);
    met = 1;
    for (int i = 0; i < betweenCount; i++) met &= is_met_between_reads(&args, between[i]);
    CHECK(met);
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

/* Three curves that share no value, set in turn as fast as possible. */
#define EQ_CURVES 3
#define EQ_TAKES 20000

static void set_curve(ka_equaliser* eq, uint32_t number)
{
    static const uint32_t bands[EQ_CURVES] = { 10, 15, 0 };
    static const double preAmps[EQ_CURVES] = { 3, -6, 0 };
    double gains[KA_EQUALISER_BANDS];
    for (int i = 0; i < KA_EQUALISER_BANDS; i++) gains[i] = number == 0 ? 12 - i : i - 12.5;
    CHECK(ka_equaliser_set(eq, preAmps[number], gains, bands[number]) == 0);
}

typedef struct { ka_equaliser* eq; _Atomic int stop; } curve_args;

static void curve_setter(void* p)
{
    curve_args* a = (curve_args*)p;
    for (uint32_t i = 0; !atomic_load(&a->stop); i++) set_curve(a->eq, i % EQ_CURVES);
}

static void test_an_equaliser_takes_whole_curves_without_a_lock_however_fast_they_change(void)
{
    static ka_equaliser eq, references[EQ_CURVES];
    for (uint32_t i = 0; i < EQ_CURVES; i++) {
        ka_equaliser_init(&references[i]);
        set_curve(&references[i], i);
        ka_equaliser_open(&references[i], 48000, 240);
    }
    ka_equaliser_init(&eq);
    ka_equaliser_open(&eq, 48000, 240);
    CHECK(atomic_is_lock_free(&eq.latest));

    curve_args args = { &eq, 0 };
    thread_start start = { curve_setter, &args };
    test_thread setter = thread_run(&start);
    int torn = 0, seen[EQ_CURVES] = { 0 };
    for (int take = 0; take < EQ_TAKES || !(seen[0] && seen[1] && seen[2]); take++) {
        ka_equaliser_restart(&eq);
        int found = 0;
        for (int i = 0; i < EQ_CURVES; i++)
            if (memcmp(&eq.curves[eq.goal], &references[i].curves[references[i].goal], sizeof(ka_curve)) == 0) { found = 1; seen[i] = 1; }
        if (!found) torn++;
        if (take % 64 == 0) yield_now();
    }
    atomic_store(&args.stop, 1);
    thread_join(setter);
    CHECK(torn == 0);
}

static void test_an_equaliser_forgets_what_has_decayed_and_what_is_not_a_number(void)
{
    static ka_equaliser eq;
    float frames[512];
    ka_equaliser_init(&eq);
    set_curve(&eq, 0);
    ka_equaliser_open(&eq, 48000, 240);
    static const float bad[2] = { NAN, INFINITY };
    for (int i = 0; i < 2; i++) {
        for (int f = 0; f < 512; f++) frames[f] = 0.25f;
        frames[100] = bad[i];
        ka_equaliser_apply(&eq, frames, 512, 1);
        memset(frames, 0, sizeof frames);
        ka_equaliser_apply(&eq, frames, 512, 1);
        int finite = 1;
        for (int f = 0; f < 512; f++) if (!isfinite(frames[f])) finite = 0;
        CHECK(finite);
    }

    /* 4 s of silence: the memory gets to 0 itself, and nothing in it was ever a denormal number after a read. */
    int normal = 1, rang = 0;
    for (int read = 0; read < 4 * 48000 / 512; read++) {
        memset(frames, 0, sizeof frames);
        ka_equaliser_apply(&eq, frames, 512, 1);
        for (int i = 0; i <= 10; i++) {
            double h = eq.history[0][0][i][0];
            if (h != 0) rang = 1;
            if (h != 0 && fabs(h) < 1e-30) normal = 0;
        }
    }
    CHECK(rang);
    CHECK(normal);
    for (int i = 0; i <= 10; i++) CHECK(eq.history[0][0][i][0] == 0 && eq.history[0][0][i][1] == 0);
}

static void test_an_equaliser_refuses_what_is_no_curve(void)
{
    ka_output* output = NULL;
    double gains[KA_EQUALISER_BANDS] = { 0 };
    CHECK(ka_output_create(KA_BACKEND_CAPTURE, &output) == KA_OK);
    CHECK(ka_output_set_equaliser(output, 0, 0, gains, 10) == KA_OK);
    CHECK(ka_output_set_equaliser(output, 1, 0, gains, 15) == KA_OK);
    CHECK(ka_output_set_equaliser(output, 1, 0, NULL, 0) == KA_OK);
    CHECK(ka_output_set_equaliser(output, 0, 0, gains, 12) == KA_ERROR_INVALID_ARGUMENT);
    CHECK(ka_output_set_equaliser(output, 0, 0, NULL, 10) == KA_ERROR_INVALID_ARGUMENT);
    CHECK(ka_output_set_equaliser(output, 2, 0, gains, 10) == KA_ERROR_INVALID_ARGUMENT);
    CHECK(ka_output_set_equaliser(output, 0, INFINITY, gains, 10) == KA_ERROR_INVALID_ARGUMENT);
    gains[3] = NAN;
    CHECK(ka_output_set_equaliser(output, 0, 0, gains, 10) == KA_ERROR_INVALID_ARGUMENT);
    ka_output_destroy(output);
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
    f[0] = NAN;
    f[1] = 0.5f;
    ka_f32_to_s32_exact(f, f, 4); /* in place, as the callback does it */
    memcpy(s, f, sizeof s);
    CHECK(s[0] == 0);
    CHECK(s[1] == 1 << 30);
    CHECK(s[2] == INT32_MIN);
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
    CHECK(ka_output_open(out, 2, 44100, NULL, 0, &rate) == KA_OK);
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
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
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
    CHECK(ka_output_open(out, 2, 48000, NULL, 0, &rate) == KA_OK);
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
        CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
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
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
    uint32_t other = rate == 44100 ? 48000 : 44100;
    CHECK(ka_output_open(out, 2, other, NULL, 0, &rate) == KA_ERROR_FORMAT_UNSUPPORTED);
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
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
    CHECK(ka_output_start(out) == KA_OK);
    sleep_ms(100);
    CHECK(ka_output_underrun_frames(out) == 0);

    /* A write, then the ring runs dry: the silence that follows is an underrun. */
    CHECK(ka_output_write(out, 0, tone, 480) == 480);
    CHECK(wait_consumed(out, 480));
    sleep_ms(100);
    CHECK(ka_output_underrun_frames(out) > 0);

    /* Reopening resets the count; after end of stream the trailing silence is not an underrun. */
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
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
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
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
    CHECK(ka_output_open(out, 2, 48000, NULL, 0, &rate) == KA_OK);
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
    CHECK(ka_output_open(out, 2, 48000, NULL, 0, &rate) == KA_OK);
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

/* ------------------------------------------------ two decks heard together */

enum { FALL = 2000, START = 100, RAMP = 240 }; /* 5 ms at 48 kHz */

/* Deck 0 sounds only on the left and deck 1 only on the right, both at full scale, so each frame
 * that is heard is the gains of the two decks. */
static void write_level(ka_output* out, int deck, uint32_t frames)
{
    static float in[2 * 10000];
    for (uint32_t i = 0; i < frames; i++) {
        in[2 * i] = deck == 0 ? 1.0f : 0.0f;
        in[2 * i + 1] = deck == 1 ? 1.0f : 0.0f;
    }
    CHECK(ka_output_write(out, deck, in, frames) == frames);
}

static ka_output* two_levels(uint32_t first, uint32_t second)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    CHECK(ka_output_create(KA_BACKEND_CAPTURE, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 48000, NULL, 0, &rate) == KA_OK);
    write_level(out, 0, first);
    write_level(out, 1, second);
    CHECK(ka_output_start(out) == KA_OK);
    return out;
}

static int is_near(double a, double b) { return fabs(a - b) < 1e-5; }

/* Whether frame i of an overlap is as the rule says: a straight line down over `fall`, one up over
 * `rise`, and both divided by their sum when that is more than 1. */
static int is_overlap_frame(const float* frame, double i, double fall, double rise)
{
    double down = i < fall ? 1.0 - i / fall : 0.0, up = i < rise ? i / rise : 1.0, sum = down + up;
    if (sum > 1.0) { down /= sum; up /= sum; }
    return is_near(frame[0], down) && is_near(frame[1], up);
}

static int is_level(const float* frames, uint32_t count, float left, float right)
{
    for (uint32_t i = 0; i < count; i++)
        if (frames[2 * i] != left || frames[2 * i + 1] != right) return 0;
    return 1;
}

static void check_overlap(uint32_t fadeIn, uint32_t rise)
{
    static float back[2 * 10000];
    uint32_t rng = 3, got = 0;
    ka_output* out = two_levels(START + FALL, 7000);
    ka_output_end_of_stream(out, 0, 1);
    CHECK(ka_output_set_overlapping_join(out, START, FALL, fadeIn) == 0);
    while (got < 7000) { /* reads that end anywhere in it */
        uint32_t want = 1 + next_random(&rng) % 700;
        if (want > 7000 - got) want = 7000 - got;
        CHECK(ka_output_capture_drain(out, back + 2 * got, want) == want);
        got += want;
        CHECK(ka_output_playing_deck(out) == (got > START));
        CHECK(ka_output_is_overlapping(out) == (got > START && got < START + FALL));
    }
    CHECK(is_level(back, START, 1.0f, 0.0f));
    int wrong = 0;
    uint32_t most = FALL > rise ? FALL : rise;
    for (uint32_t i = 0; i < most; i++)
        if (!is_overlap_frame(back + 2 * (START + i), i, FALL, rise)) wrong++;
    CHECK(wrong == 0);
    CHECK(is_level(back + 2 * (START + most), 7000 - START - most, 0.0f, 1.0f)); /* unchanged, not nearly */
    CHECK(ka_output_read_position(out, 0) == START + FALL);
    CHECK(ka_output_read_position(out, 1) == 7000 - START);
    CHECK(ka_output_frames_consumed(out) == 7000);
    ka_output_destroy(out);
}

static void test_an_overlap_fades_one_deck_out_and_the_other_in_and_never_adds_up_to_more_than_one(void)
{
    check_overlap(400, 400);
    check_overlap(0, RAMP);     /* never at once */
    check_overlap(FALL, FALL);  /* they add up to 1 all along */
    check_overlap(5000, 5000);  /* it still fades in when the old one is silent */
}

/* The level of each deck glides: no step is steeper than a ramp of 5 ms. */
static int has_no_click(const float* frames, uint32_t count)
{
    for (uint32_t i = 2; i < 2 * count; i++)
        if (fabsf(frames[i] - frames[i - 2]) > 1.01f / RAMP) return 0;
    return 1;
}

static void check_old_deck_that_ends_sooner(int complete)
{
    static float back[2 * 10000];
    for (uint32_t frames = START + 1; frames < START + FALL; frames += 211) {
        ka_output* out = two_levels(frames, 6000);
        ka_output_set_overlapping_join(out, START, FALL, 400);
        uint32_t before = frames / 2; /* the end is known while it plays */
        CHECK(ka_output_capture_drain(out, back, before) == before);
        ka_output_end_of_stream(out, 0, complete);
        CHECK(ka_output_capture_drain(out, back + 2 * before, 4000) == 4000);
        CHECK(has_no_click(back, frames));
        if (frames >= before + RAMP) CHECK(has_no_click(back, before + 4000)); /* else it is over before any fade can be */
        CHECK(!ka_output_is_overlapping(out));
        CHECK(is_level(back + 2 * (START + FALL), 1000, 0.0f, 1.0f));
        ka_output_destroy(out);
    }
}

static void test_an_old_deck_that_ends_sooner_than_expected_is_silent_by_then(void)
{
    check_old_deck_that_ends_sooner(1);
}

static void test_an_old_deck_that_breaks_off_fades_out_with_the_frames_it_has(void)
{
    check_old_deck_that_ends_sooner(0);
}

static void test_an_old_deck_that_goes_on_longer_than_expected_is_silent_when_the_overlap_ends(void)
{
    static float back[2 * 4000];
    ka_output* out = two_levels(5000, 6000);
    ka_output_set_overlapping_join(out, START, FALL, 400);
    CHECK(ka_output_capture_drain(out, back, 4000) == 4000);
    CHECK(has_no_click(back, 4000));
    CHECK(is_level(back + 2 * (START + FALL), 4000 - START - FALL, 0.0f, 1.0f));
    CHECK(ka_output_read_position(out, 0) == START + FALL);
    ka_output_destroy(out);
}

static void test_an_overlap_asked_for_late_starts_at_once_and_ends_when_it_would_have(void)
{
    static float back[2 * 4000];
    ka_output* out = two_levels(START + FALL, 6000);
    ka_output_end_of_stream(out, 0, 1);
    CHECK(ka_output_capture_drain(out, back, 600) == 600);
    ka_output_set_overlapping_join(out, START, FALL, 400);
    CHECK(ka_output_capture_drain(out, back, 4000) == 4000);
    int wrong = 0;
    uint32_t left = START + FALL - 600;
    for (uint32_t i = 0; i < left; i++) if (!is_overlap_frame(back + 2 * i, i, left, 400)) wrong++;
    CHECK(wrong == 0);
    CHECK(is_level(back + 2 * left, 4000 - left, 0.0f, 1.0f));
    ka_output_destroy(out);
}

static void test_a_deck_that_is_over_before_the_overlap_is_due_is_joined_at_its_end(void)
{
    static float back[2 * 400];
    ka_output* out = two_levels(START, 6000);
    ka_output_end_of_stream(out, 0, 1);
    ka_output_set_overlapping_join(out, 1000, FALL, 400);
    CHECK(ka_output_capture_drain(out, back, 400) == 400);
    CHECK(is_level(back, START, 1.0f, 0.0f));
    CHECK(is_level(back + 2 * START, 400 - START, 0.0f, 1.0f));
    CHECK(!ka_output_is_overlapping(out));
    ka_output_destroy(out);
}

static void test_an_overlap_taken_back_in_time_does_not_happen(void)
{
    static float back[2 * 400];
    ka_output* out = two_levels(3000, 6000);
    ka_output_set_overlapping_join(out, START, FALL, 400);
    CHECK(ka_output_capture_drain(out, back, START) == START); /* the next frame would begin it */
    CHECK(ka_output_set_join(out, 0) == 0);
    CHECK(ka_output_capture_drain(out, back, 400) == 400);
    CHECK(is_level(back, 400, 1.0f, 0.0f));
    /* And at another place instead. */
    ka_output_set_overlapping_join(out, 1000, FALL, 400);
    CHECK(ka_output_capture_drain(out, back, 400) == 400);
    CHECK(is_level(back, 400, 1.0f, 0.0f));
    CHECK(ka_output_capture_drain(out, back, 400) == 400);
    CHECK(ka_output_set_join(out, 0) == 1); /* too late now */
    ka_output_destroy(out);
}

/* Were one to go on alone, the other would be heard late and at the wrong gain. */
static void test_decks_that_are_heard_together_wait_for_each_other(void)
{
    static float back[2 * 10000];
    for (int late = 0; late < 2; late++) {
        ka_output* out = two_levels(late == 0 ? 700 : 3000, late == 1 ? 600 : 6000);
        ka_output_set_overlapping_join(out, START, FALL, 400);
        CHECK(ka_output_capture_drain(out, back, 3000) == 700);
        CHECK(ka_output_capture_drain(out, back + 2 * 700, 3000) == 0);
        write_level(out, late, 3000);
        CHECK(ka_output_capture_drain(out, back + 2 * 700, 2000) == 2000);
        int wrong = 0;
        for (uint32_t i = 0; i < FALL; i++) if (!is_overlap_frame(back + 2 * (START + i), i, FALL, 400)) wrong++;
        CHECK(wrong == 0);
        ka_output_destroy(out);
    }
}

static void test_a_new_deck_that_is_over_leaves_the_old_one_to_fade_out(void)
{
    static float back[2 * 3000];
    ka_output* out = two_levels(START + FALL, 500);
    ka_output_end_of_stream(out, 0, 1);
    ka_output_end_of_stream(out, 1, 1);
    ka_output_set_overlapping_join(out, START, FALL, RAMP);
    CHECK(ka_output_capture_drain(out, back, 3000) == START + FALL);
    int wrong = 0;
    for (uint32_t i = 500; i < FALL; i++) {
        double down = 1.0 - (double)i / FALL;
        if (!is_near(back[2 * (START + i)], down / (1.0 + down)) || back[2 * (START + i) + 1] != 0.0f) wrong++;
    }
    CHECK(wrong == 0);
    ka_output_destroy(out);
}

static void test_the_volume_and_a_pause_act_on_both_decks_of_an_overlap(void)
{
    static float back[2 * 4000];
    ka_output* out = two_levels(START + FALL, 7000);
    ka_output_set_volume(out, 0.5f);
    CHECK(ka_output_stop(out) == KA_OK && ka_output_start(out) == KA_OK); /* without the glide */
    ka_output_set_overlapping_join(out, START, FALL, 400);
    uint32_t place = START + 300; /* while the new one still fades in */
    CHECK(ka_output_capture_drain(out, back, place) == place);
    ka_output_fade_out(out, 5);
    CHECK(ka_output_capture_drain(out, back, 1000) == RAMP);
    CHECK(ka_output_capture_drain(out, back + 2 * RAMP, 1000) == 0); /* held: neither deck moves */
    CHECK(ka_output_is_overlapping(out));
    int wrong = 0;
    for (uint32_t i = 0; i < RAMP; i++) {
        double level = 0.5 * (1.0 - (i + 1.0) / RAMP);
        float gains[2] = { level > 0 ? (float)(back[2 * i] / level) : 0, level > 0 ? (float)(back[2 * i + 1] / level) : 0 };
        if (level > 0.01 && !is_overlap_frame(gains, 300 + i, FALL, 400)) wrong++;
    }
    CHECK(wrong == 0);
    ka_output_fade_in(out, 0);
    CHECK(ka_output_capture_drain(out, back, 3000) == 3000);
    for (uint32_t i = 0; i < 3000; i++) {
        float gains[2] = { 2.0f * back[2 * i], 2.0f * back[2 * i + 1] };
        if (!is_overlap_frame(gains, 300 + RAMP + i, FALL, 400)) wrong++;
    }
    CHECK(wrong == 0);
    ka_output_destroy(out);
}

static void test_playing_a_deck_ends_the_overlap(void)
{
    static float back[2 * 500];
    ka_output* out = two_levels(START + FALL, 6000);
    ka_output_set_overlapping_join(out, START, FALL, 5000);
    CHECK(ka_output_capture_drain(out, back, 500) == 500);
    ka_output_play_deck(out, 1);
    CHECK(!ka_output_is_overlapping(out));
    CHECK(ka_output_capture_drain(out, back, 500) == 500);
    CHECK(is_level(back, 500, 0.0f, 1.0f)); /* nor does it still fade in */
    CHECK(ka_output_read_position(out, 0) == 500);
    ka_output_destroy(out);
}

static void test_an_overlap_that_is_cut_short_ends_within_5_ms_without_a_click(void)
{
    static float back[2 * 4000];
    ka_output* out = two_levels(START + FALL, 6000);
    ka_output_end_overlap(out); /* there is none, and the next one is not cut */
    ka_output_set_overlapping_join(out, START, FALL, 5000);
    CHECK(ka_output_capture_drain(out, back, 1000) == 1000);
    CHECK(ka_output_is_overlapping(out));
    ka_output_end_overlap(out);
    CHECK(ka_output_capture_drain(out, back + 2 * 1000, 100) == 100);
    ka_output_end_overlap(out); /* asked for again, it doesn't take longer */
    CHECK(ka_output_capture_drain(out, back + 2 * 1100, 2900) == 2900);
    CHECK(!ka_output_is_overlapping(out));
    CHECK(has_no_click(back, 4000));
    CHECK(back[2 * (1000 + RAMP - 1)] > 0.0f && back[2 * (1000 + RAMP)] == 0.0f);
    CHECK(ka_output_read_position(out, 0) == 1000 + RAMP);
    CHECK(is_near(back[2 * 3999 + 1], (3999 - START) / 5000.0)); /* the new one still fades in as before */
    ka_output_destroy(out);
}

/* The old deck has `left` frames when the cut begins, and the next ones are late for good. */
static void test_a_cut_does_not_wait_for_an_old_deck_that_is_late(void)
{
    for (uint32_t left = 0; left <= 100; left += 50) {
        static float back[2 * 4000];
        ka_output* out = two_levels(1000 + left, 6000);
        ka_output_set_overlapping_join(out, START, FALL, 400);
        CHECK(ka_output_capture_drain(out, back, 1000) == 1000);
        if (left == 0) CHECK(ka_output_capture_drain(out, back + 2 * 1000, 100) == 0); /* without a cut both wait */
        CHECK(ka_output_is_overlapping(out));
        ka_output_end_overlap(out);
        CHECK(ka_output_capture_drain(out, back + 2 * 1000, 3000) == 3000);
        CHECK(!ka_output_is_overlapping(out));
        CHECK(has_no_click(back, 4000)); /* it goes on at its last level while its gain falls */
        CHECK(is_level(back + 2 * (1000 + RAMP), 3000 - RAMP, 0.0f, 1.0f));
        ka_output_destroy(out);
    }
}

/* The next overlap can begin while the fade in of the one before still runs. */
static void test_a_deck_that_still_fades_in_fades_out_from_the_level_it_has_reached(void)
{
    static float back[2 * 9000];
    ka_output* out = two_levels(START + FALL, 6000);
    ka_output_end_of_stream(out, 0, 1);
    ka_output_set_overlapping_join(out, START, FALL, 5000);
    CHECK(ka_output_capture_drain(out, back, 2500) == 2500); /* deck 1 is at 2400 of 5000 */
    ka_output_flush(out, 0, NULL, 0);
    write_level(out, 0, 6000);
    ka_output_set_overlapping_join(out, 3000, FALL, 400);
    CHECK(ka_output_capture_drain(out, back + 2 * 2500, 4000) == 4000);
    CHECK(has_no_click(back, 6500));
    CHECK(is_near(back[2 * (START + 3000) + 1], 0.6));
    CHECK(is_near(back[2 * (START + 3000 + FALL / 2)] + back[2 * (START + 3000 + FALL / 2) + 1], 1.0));
    ka_output_destroy(out);
}

enum { OVERLAP_ROUNDS = 1500, OVERLAP_STREAM = 1500, DECKS_HEARD = 2 };

typedef struct { ka_output* out; _Atomic int done; int clicks; int loud; } overlap_args;

static void overlap_consumer(void* p)
{
    overlap_args* a = (overlap_args*)p;
    static float chunk[2 * 778]; /* with the last frame of the one before in front */
    uint32_t rng = 5;
    chunk[0] = 1.0f;
    for (;;) {
        int finished = atomic_load(&a->done);
        uint32_t n = ka_output_capture_drain(a->out, chunk + 2, 1 + next_random(&rng) % 777);
        if (n == 0 && finished) return;
        if (n == 0) { yield_now(); continue; }
        if (!has_no_click(chunk, n + 1)) a->clicks++;
        for (uint32_t i = 1; i <= n; i++) if (chunk[2 * i] + chunk[2 * i + 1] > 1.00001f) a->loud++;
        chunk[0] = chunk[2 * n];
        chunk[1] = chunk[2 * n + 1];
    }
}

/* As much more of the level of a deck as fits. */
static void feed(ka_output* out, int deck)
{
    static float level[DECKS_HEARD][2 * OVERLAP_STREAM];
    for (uint32_t i = 0; i < OVERLAP_STREAM; i++) level[deck][2 * i + deck] = 1.0f;
    if (ka_output_writable(out, deck) >= OVERLAP_STREAM) ka_output_write(out, deck, level[deck], OVERLAP_STREAM);
}

/* Overlaps that follow each other while another thread plays, some asked for late and some taken
 * back: whatever the moment, no level jumps. */
static void test_overlaps_never_click_while_the_output_runs(void)
{
    ka_output* out = two_levels(OVERLAP_STREAM, 0);
    overlap_args args = { out, 0, 0, 0 };
    thread_start start = { overlap_consumer, &args };
    test_thread consumer = thread_run(&start);
    int playing = 0;
    uint32_t rng = 11;
    for (int round = 1; round < OVERLAP_ROUNDS; round++) {
        int other = !playing;
        while (ka_output_is_overlapping(out)) { feed(out, 0); feed(out, 1); }
        ka_output_flush(out, other, NULL, 0);
        feed(out, other);
        uint64_t at = ka_output_read_position(out, playing) + next_random(&rng) % 1200;
        ka_output_set_overlapping_join(out, at, 300, next_random(&rng) % 500);
        if (round % 3 == 0 && ka_output_set_join(out, 0) == playing) {
            feed(out, playing);
            CHECK(ka_output_playing_deck(out) == playing); /* it was in time, so it stays */
            ka_output_set_overlapping_join(out, at, 300, 0);
        }
        while (ka_output_playing_deck(out) == playing) feed(out, playing);
        playing = other;
    }
    while (ka_output_is_overlapping(out)) { feed(out, 0); feed(out, 1); }
    atomic_store(&args.done, 1);
    thread_join(consumer);
    CHECK(args.clicks == 0);
    CHECK(args.loud == 0);
    ka_output_destroy(out);
}

static void test_a_flush_brings_100_ms_to_a_full_deck_at_any_rate(void)
{
    static float in[2 * 192000];
    ka_output* out = NULL;
    uint32_t rate = 0;
    CHECK(ka_output_create(KA_BACKEND_CAPTURE, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 192000, NULL, 0, &rate) == KA_OK);
    CHECK(ka_output_start(out) == KA_OK);
    CHECK(ka_output_write(out, 0, in, 192000) == 192000);
    CHECK(ka_output_flush(out, 0, in, 19200) == 19200);
    ka_output_destroy(out);
}

/* ------------------------------------------------ a longer buffer, and one that runs dry */

static void test_a_deck_holds_30_s_and_flushes_and_fades_as_before(void)
{
    enum { RATE = 48000 };
    static float in[2 * 31 * RATE], out[2 * RATE];
    ka_output* o = NULL;
    uint32_t rate = 0;
    for (size_t i = 0; i < 2 * 31 * RATE; i++) in[i] = 0.5f;
    CHECK(ka_output_create(KA_BACKEND_CAPTURE, &o) == KA_OK);
    CHECK(ka_output_resize_deck(o, 0, 30000) == KA_ERROR_NOT_OPEN);
    CHECK(ka_output_open(o, 2, RATE, NULL, 0, &rate) == KA_OK);
    CHECK(ka_output_resize_deck(o, 2, 30000) == KA_ERROR_INVALID_ARGUMENT);
    CHECK(ka_output_resize_deck(o, 0, 0) == KA_ERROR_INVALID_ARGUMENT);
    CHECK(ka_output_start(o) == KA_OK);
    CHECK(ka_output_write(o, 0, in, 31 * RATE) == RATE);
    CHECK(ka_output_resize_deck(o, 0, 30000) == 1);
    CHECK(ka_output_write(o, 0, in, 31 * RATE) == 29 * RATE);
    CHECK(ka_output_write(o, 1, in, 31 * RATE) == RATE); /* the other one is as it was */

    ka_output_fade_out(o, 0);
    CHECK(ka_output_capture_drain(o, out, RATE) == RATE / 200);
    CHECK(ka_output_is_faded_out(o));
    CHECK(ka_output_flush(o, 0, in, RATE / 10) == RATE / 10);
    CHECK(ka_output_resize_deck(o, 0, 1000) == 1);
    CHECK(ka_output_writable(o, 0) == RATE - RATE / 10);
    ka_output_destroy(o);
}

/* What is left of a stream that broke off, as at a seek on a slow disk, ends without a click. A file's own end is not touched. */
static void test_a_stream_that_breaks_off_falls_silent_over_its_last_5_ms(void)
{
    static float back[2 * 4000];
    for (int isLate = 0; isLate < 2; isLate++) {
        ka_output* out = two_levels(1000, 10);
        if (isLate) CHECK(ka_output_capture_drain(out, back, 900) == 900); /* only 100 are left when it breaks off */
        uint32_t before = isLate ? 900 : 0, fall = isLate ? 100 : RAMP;
        ka_output_end_of_stream(out, 0, 0);
        for (uint32_t done = before; done < 1000; done += 50) CHECK(ka_output_capture_drain(out, back + 2 * done, 50) == 50);
        CHECK(is_level(back, 1000 - fall, 1.0f, 0.0f));
        for (uint32_t i = 1; i <= fall; i++) CHECK(fabsf(back[2 * (1000 - i)] - (float)(i - 1) / (float)fall) < 1e-5f);
        ka_output_destroy(out);
    }

    ka_output* whole = two_levels(1000, 10);
    ka_output_end_of_stream(whole, 0, 1);
    CHECK(ka_output_capture_drain(whole, back, 4000) == 1000);
    CHECK(is_level(back, 1000, 1.0f, 0.0f));
    ka_output_destroy(whole);
}

/* ------------------------------------------------ another device */

/* Falls silent as before a change of device, and goes on at 96 kHz with these frames in the decks. */
static void reopen_at_twice_the_rate(ka_output* out, float* fall, uint32_t first, uint32_t second)
{
    static float back[2 * 1000];
    uint32_t rate = 0;
    ka_output_silence(out);
    CHECK(!ka_output_is_silenced(out));
    CHECK(ka_output_capture_drain(out, fall ? fall : back, 1000) == RAMP);
    CHECK(ka_output_is_silenced(out));
    CHECK(ka_output_capture_drain(out, back, 1000) == 0); /* and it holds there */
    CHECK(ka_output_reopen(out, 96000, NULL, 0, &rate) == KA_OK);
    CHECK(rate == 96000);
    CHECK(!ka_output_is_silenced(out));
    CHECK(ka_output_read_position(out, 0) == 0 && ka_output_read_position(out, 1) == 0);
    write_level(out, 0, first);
    write_level(out, 1, second);
    CHECK(ka_output_capture_drain(out, back, 1000) == 0); /* it is stopped */
    CHECK(ka_output_start(out) == KA_OK);
}

static void test_another_device_goes_on_with_the_deck_that_plays_and_without_a_click(void)
{
    static float back[2 * 2000], fall[2 * 1000];
    ka_output* out = two_levels(2000, 2000);
    ka_output_play_deck(out, 1);
    ka_output_set_join(out, 1);
    CHECK(ka_output_capture_drain(out, back, 100) == 100);
    reopen_at_twice_the_rate(out, fall, 2000, 1500);
    ka_output_end_of_stream(out, 1, 1);
    CHECK(ka_output_playing_deck(out) == 1);
    CHECK(ka_output_capture_drain(out, back, 2000) == 1500); /* the join was taken back */
    CHECK(has_no_click(fall, RAMP));
    CHECK(fall[2 * (RAMP - 1) + 1] == 0.0f);
    CHECK(has_no_click(back, 1500));
    CHECK(is_near(back[1], 1.0 / (2 * RAMP)));
    CHECK(is_level(back + 2 * (2 * RAMP - 1), 1500 - 2 * RAMP + 1, 0.0f, 1.0f));
    ka_output_destroy(out);
}

static void test_an_overlap_goes_on_at_another_rate_from_the_gains_it_has_reached(void)
{
    static float back[2 * 4000];
    enum { DONE = 1000, RISE = 1600 };
    ka_output* out = two_levels(START + FALL, 4000);
    ka_output_set_overlapping_join(out, START, FALL, RISE);
    CHECK(ka_output_capture_drain(out, back, START + DONE) == START + DONE);
    reopen_at_twice_the_rate(out, NULL, 2 * (FALL - DONE - RAMP), 4000);
    CHECK(ka_output_playing_deck(out) == 1);
    CHECK(ka_output_is_overlapping(out));
    CHECK(ka_output_capture_drain(out, back, 4000) == 4000);
    CHECK(!ka_output_is_overlapping(out));
    int wrong = 0;
    for (uint32_t i = 2 * RAMP; i < 4000; i++) /* the frames of the old rate are two each */
        if (!is_overlap_frame(back + 2 * i, DONE + RAMP + i / 2.0, FALL, RISE)) wrong++;
    CHECK(wrong == 0);
    ka_output_destroy(out);
}

static void test_an_overlap_that_is_being_cut_is_over_on_another_device(void)
{
    static float back[2 * 1000];
    uint32_t rate = 0;
    ka_output* out = two_levels(START + FALL, 4000);
    ka_output_set_overlapping_join(out, START, FALL, 0);
    CHECK(ka_output_capture_drain(out, back, 500) == 500);
    ka_output_end_overlap(out);
    CHECK(ka_output_reopen(out, 44100, NULL, 0, &rate) == KA_OK);
    CHECK(!ka_output_is_overlapping(out));
    CHECK(ka_output_playing_deck(out) == 1);
    write_level(out, 1, 1000);
    CHECK(ka_output_start(out) == KA_OK);
    CHECK(ka_output_capture_drain(out, back, 1000) == 1000);
    CHECK(is_level(back, 1000, 0.0f, 1.0f));
    ka_output_destroy(out);
}

static void test_a_fade_goes_on_at_another_rate_and_a_hold_stays(void)
{
    static float back[2 * 10000];
    uint32_t rate = 0;
    ka_output* out = two_levels(9000, 0);
    ka_output_fade_out(out, 100); /* 4800 frames */
    CHECK(ka_output_capture_drain(out, back, 1000) == 1000);
    reopen_at_twice_the_rate(out, NULL, 9000, 0);
    uint32_t left = 2 * (4800 - 1000 - RAMP);
    CHECK(!ka_output_is_faded_out(out));
    CHECK(ka_output_capture_drain(out, back, 10000) == left);
    CHECK(is_near(back[2 * 2 * RAMP], 1.0 - log(100.0 * (1000 + 2 * RAMP + 0.5) / 4800) / log(100.0)));
    CHECK(ka_output_is_faded_out(out));

    /* Held, it falls silent at once and is held on the next device too, until the fade in. */
    ka_output_silence(out);
    CHECK(ka_output_is_silenced(out));
    CHECK(ka_output_reopen(out, 48000, NULL, 0, &rate) == KA_OK);
    CHECK(ka_output_is_faded_out(out));
    write_level(out, 0, 1000);
    CHECK(ka_output_start(out) == KA_OK);
    CHECK(ka_output_capture_drain(out, back, 1000) == 0);
    ka_output_fade_in(out, 0);
    CHECK(ka_output_capture_drain(out, back, 1000) == 1000);
    ka_output_destroy(out);
}

static void test_null_backend_lists_its_device_and_opens_it_by_its_id(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    ka_device devices[2];
    static float tone[2 * 480];
    CHECK(ka_list_devices(KA_BACKEND_NULL, 0, devices, 2) == 1);
    CHECK(ka_list_devices(KA_BACKEND_NULL, 0, NULL, 0) == 1);
    CHECK(ka_list_devices(KA_BACKEND_CAPTURE, 0, devices, 2) == KA_ERROR_INVALID_ARGUMENT);
    CHECK(devices[0].name[0] != 0);
    CHECK(ka_list_devices(KA_BACKEND_NULL, 1, devices + 1, 1) == 1);
    CHECK(strcmp(devices[1].id, devices[0].id) == 0 && !devices[0].cardId[0]); /* it is the same in both modes */

    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
    CHECK(ka_output_list_devices(out, devices + 1, 1) == 1);
    CHECK(strcmp(devices[0].id, devices[1].id) == 0);
    CHECK(ka_output_open(out, 2, 0, "another", 0, &rate) == KA_ERROR_NO_DEVICE);
    CHECK(ka_output_open(out, 2, 0, devices[0].id, 0, &rate) == KA_OK);
    CHECK(ka_output_start(out) == KA_OK);
    for (int i = 0; i < 3; i++) { /* while it runs */
        ka_output_silence(out);
        for (int ms = 0; ms < 5000 && !ka_output_is_silenced(out); ms += 5) {
            ka_output_write(out, 0, tone, 480); /* a cut goes on without frames, but these are there */
            sleep_ms(5);
        }
        CHECK(ka_output_is_silenced(out));
        CHECK(ka_output_reopen(out, 0, i == 1 ? NULL : devices[0].id, 0, &rate) == KA_OK);
        CHECK(!ka_output_has_default_moved(out));
        CHECK(ka_output_write(out, 0, tone, 480) == 480);
        CHECK(ka_output_start(out) == KA_OK);
        CHECK(wait_consumed(out, 480));
    }
    CHECK(ka_output_reopen(out, 0, "another", 0, &rate) == KA_ERROR_NO_DEVICE);
    CHECK(ka_output_start(out) == KA_ERROR_NOT_OPEN);
    ka_output_destroy(out);
}

static void test_the_default_device_has_moved_when_another_one_or_another_rate_is_to_be_played(void)
{
    ma_device_id opened, other;
    ma_device_info now;
    memset(&opened, 0, sizeof opened);
    memset(&other, 0, sizeof other);
    memset(&now, 0, sizeof now);
    memcpy(&other, "2", 1);
    now.id = opened;
    now.nativeDataFormatCount = 1;
    now.nativeDataFormats[0].sampleRate = 48000;

    ma_backend backends[] = { ma_backend_wasapi, ma_backend_coreaudio, ma_backend_pulseaudio, ma_backend_alsa };
    for (int i = 0; i < 4; i++) {
        CHECK(!ka_devices_has_default_moved(backends[i], &opened, 48000, 48000, &now));
        CHECK(ka_devices_has_default_moved(backends[i], &opened, 48000, 44100, &now)); /* the stream runs at another rate */
    }

    now.id = other;
    CHECK(ka_devices_has_default_moved(ma_backend_wasapi, &opened, 48000, 48000, &now));
    CHECK(!ka_devices_has_default_moved(ma_backend_coreaudio, &opened, 48000, 48000, &now)); /* the stream is there already */
    CHECK(!ka_devices_has_default_moved(ma_backend_pulseaudio, &opened, 48000, 48000, &now));
    now.nativeDataFormats[0].sampleRate = 44100;
    CHECK(ka_devices_has_default_moved(ma_backend_pulseaudio, &opened, 48000, 48000, &now)); /* it is there, but resampled */
    now.nativeDataFormatCount = 0;
    CHECK(!ka_devices_has_default_moved(ma_backend_pulseaudio, &opened, 48000, 48000, &now)); /* nobody knows */

    CHECK(ka_devices_has_default_moved(ma_backend_wasapi, &opened, 48000, 48000, NULL)); /* to say that there is none */
    CHECK(!ka_devices_has_default_moved(ma_backend_pulseaudio, &opened, 48000, 48000, NULL));
}

static void test_a_stream_that_the_system_moves_says_so_and_is_silent_at_another_rate(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    static float frames[2 * 480], heard[2 * 480], silence[2 * 480];
    fill_sequence(frames, 1, 480, 2);
    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
    CHECK(ka_output_write(out, 0, frames, 480) == 480);
    ma_device* device = ka_output_device(out); /* it is not started: the test is its thread */
    CHECK(!ka_output_has_default_moved(out));

    ma_device_notification moved;
    memset(&moved, 0, sizeof moved);
    moved.pDevice = device;
    moved.type = ma_device_notification_type_rerouted;
    device->playback.internalSampleRate = rate / 2;
    device->onNotification(&moved);
    ka_output_wake(out);
    CHECK(ka_output_wait_events(out) == (KA_EVENT_WAKE | KA_EVENT_DEFAULT_CHANGED));
    CHECK(ka_output_has_default_moved(out));
    memcpy(heard, frames, sizeof heard);
    device->onData(device, heard, NULL, 480);
    CHECK(memcmp(heard, silence, sizeof heard) == 0);
    CHECK(ka_output_frames_consumed(out) == 0);
    CHECK(ka_output_read_position(out, 0) == 0);

    device->playback.internalSampleRate = rate;
    device->onData(device, heard, NULL, 480);
    CHECK(memcmp(heard, frames, sizeof heard) == 0); /* none was lost meanwhile */
    ka_output_destroy(out);
}

static void test_a_device_is_opened_at_its_own_rate_and_never_moved_behind_the_host(void)
{
    ka_output* out = NULL;
    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
    ma_device_config config = ka_output_device_config(out, 2, NULL, 0, 44100);
    CHECK(config.sampleRate == 0);
    CHECK(config.playback.shareMode == ma_share_mode_shared);
    CHECK(config.wasapi.noAutoConvertSRC);
    CHECK(config.wasapi.noAutoStreamRouting);
    ma_device_id id;
    config = ka_output_device_config(out, 2, &id, 1, 44100);
    CHECK(config.sampleRate == 44100);
    CHECK(config.playback.format == ma_format_s32);
    CHECK(config.playback.shareMode == ma_share_mode_exclusive);
    ka_output_destroy(out);
}

static void test_an_exclusive_output_plays_integers_and_a_shared_one_floats(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    static float samples[2 * 480];
    static int32_t taken[2 * 480];
    ka_device device;
    for (int i = 0; i < 2 * 480; i++) samples[i] = (float)((i * 68 - 32768) / 32768.0);
    for (int b = 0; b < 2; b++) {
        CHECK(ka_output_create(b ? KA_BACKEND_NULL : KA_BACKEND_CAPTURE, &out) == KA_OK);
        CHECK(ka_list_devices(KA_BACKEND_NULL, 0, &device, 1) == 1);
        CHECK(!b || ka_output_open(out, 2, 44100, NULL, 1, &rate) == KA_ERROR_INVALID_ARGUMENT); /* nobody named one */
        CHECK(ka_output_open(out, 2, 44100, device.id, 1, &rate) == KA_OK);
        CHECK(rate == 44100);
        for (int exclusive = 1; exclusive >= 0; exclusive--) {
            CHECK(ka_output_write(out, 0, samples, 480) == 480);
            if (b) {
                ma_device* opened = ka_output_device(out);
                opened->onData(opened, taken, NULL, 480);
            } else {
                CHECK(ka_output_start(out) == KA_OK);
                CHECK(ka_output_capture_drain_s32(out, taken, 480) == (exclusive ? 480u : 0u));
                if (!exclusive) CHECK(ka_output_capture_drain(out, (float*)taken, 480) == 480);
            }
            int changed = 0;
            for (int i = 0; exclusive && i < 2 * 480; i++) changed += taken[i] != (i * 68 - 32768) * 65536;
            CHECK(changed == 0);
            CHECK(exclusive || memcmp(taken, samples, sizeof samples) == 0);
            CHECK(ka_output_reopen(out, 0, device.id, 0, &rate) == KA_OK);
        }
        ka_output_destroy(out);
    }
}

/* A stop can drop what a device has taken but not yet played. */
static void test_an_output_is_silenced_once_the_device_has_played_what_it_took(void)
{
    CHECK(ka_devices_lost_on_close(ma_backend_wasapi, 0, 480, 3) == 1);
    CHECK(ka_devices_lost_on_close(ma_backend_wasapi, 1, 480, 3) == 2880);
    CHECK(ka_devices_lost_on_close(ma_backend_coreaudio, 0, 480, 3) == 960);
    CHECK(ka_devices_lost_on_close(ma_backend_pulseaudio, 0, 480, 3) == 480);
    CHECK(ka_devices_lost_on_close(ma_backend_alsa, 0, 480, 3) == 1440);

    ka_output* out = NULL;
    uint32_t rate = 0;
    static float frames[2 * 48000], block[2 * 480];
    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
    ma_device* device = ka_output_device(out);
    ma_context* context = ka_output_context(out);
    ma_uint32 period = device->playback.internalPeriodSizeInFrames;
    device->playback.internalPeriodSizeInFrames = 480;
    device->playback.internalPeriods = 3;
    CHECK(ka_output_write(out, 0, frames, 24000) == 24000);
    /* As if it ran, but the test is its thread. */
    ma_device_state state = device->state.value;
    device->state.value = ma_device_state_started;

    context->backend = ma_backend_alsa;
    ka_output_fade_out(out, 0);
    for (int i = 0; i < 9; i++) device->onData(device, block, NULL, 480);
    ka_output_fade_in(out, 0); /* that hold is over, and doesn't count for the next */
    device->onData(device, block, NULL, 480);
    ka_output_silence(out);
    CHECK(!ka_output_is_silenced(out));
    device->onData(device, block, NULL, 480); /* the fall ends in here */
    for (int i = 0; i < 3; i++) {
        CHECK(!ka_output_is_silenced(out));
        device->onData(device, block, NULL, 480);
    }
    CHECK(ka_output_is_silenced(out));

    context->backend = ma_backend_null;
    device->state.value = state;
    device->playback.internalPeriodSizeInFrames = period;
    ka_output_destroy(out);
}

static struct { ma_result (*write)(ma_device*, const void*, ma_uint32, ma_uint32*); float frames[2 * 48000]; uint32_t count; } g_nullPlayed;

static ma_result write_and_keep(ma_device* device, const void* frames, ma_uint32 count, ma_uint32* written)
{
    uint32_t room = 48000 - g_nullPlayed.count, kept = count < room ? count : room;
    memcpy(g_nullPlayed.frames + 2 * (size_t)g_nullPlayed.count, frames, kept * 2 * sizeof(float));
    g_nullPlayed.count += kept;
    return g_nullPlayed.write(device, frames, count, written);
}

/* miniaudio itself keeps nothing back that a stop would lose: neither the last frame of a file nor the 5 ms of a cut. */
static void test_a_running_device_gets_all_the_sound_before_it_stops(void)
{
    enum { LENGTH = 5003 };
    static float frames[2 * 24000];
    for (int i = 0; i < 2 * 24000; i++) frames[i] = 0.5f;
    for (int atEnd = 0; atEnd < 2; atEnd++) {
        ka_output* out = NULL;
        uint32_t rate = 0, written = atEnd ? LENGTH : 24000;
        CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
        g_nullPlayed.write = ka_output_context(out)->callbacks.onDeviceWrite;
        g_nullPlayed.count = 0;
        ka_output_context(out)->callbacks.onDeviceWrite = write_and_keep;
        CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
        CHECK(ka_output_device(out)->playback.internalFormat == ma_format_f32 && ka_output_device(out)->playback.internalChannels == 2);
        CHECK(ka_output_write(out, 0, frames, written) == written);
        ka_output_end_of_stream(out, 0, 1);
        CHECK(ka_output_start(out) == KA_OK);
        CHECK(wait_consumed(out, LENGTH));
        ka_output_silence(out);
        for (int ms = 0; ms < 5000 && !ka_output_is_silenced(out); ms++) sleep_ms(1);
        CHECK(ka_output_stop(out) == KA_OK);

        uint32_t sounding = 0;
        float highest = 0;
        for (uint32_t i = 0; i < g_nullPlayed.count; i++) {
            float now = g_nullPlayed.frames[2 * i], next = i + 1 < g_nullPlayed.count ? g_nullPlayed.frames[2 * (i + 1)] : 0;
            if (now != 0) sounding = i + 1;
            if (fabsf(next - now) > highest) highest = fabsf(next - now);
        }
        CHECK(g_nullPlayed.count < 48000);
        if (atEnd) CHECK(sounding == LENGTH);
        else CHECK(sounding > LENGTH && highest < 0.006f); /* 0.5 in 240 frames is 0.002 for each */
        ka_output_destroy(out);
    }
}

static ma_result list_nothing(ma_context* context, ma_enum_devices_callback_proc callback, void* user)
{
    (void)context; (void)callback; (void)user;
    return MA_ERROR;
}

static void test_a_list_over_a_dead_connection_is_read_over_a_new_one(void)
{
    ka_output* out = NULL;
    ka_device device;
    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
    ka_output_context(out)->callbacks.onContextEnumerateDevices = list_nothing;
    CHECK(ka_devices_list(ka_output_context(out), &device, 1) == KA_ERROR_DEVICE_FAILED);
    CHECK(ka_output_list_devices(out, &device, 1) == 1);
    CHECK(device.name[0] != 0);
    ka_output_destroy(out);
}

#if defined(_WIN32)
/* What Windows calls when the default device changes, which no test may do. Nothing is opened. */
static void test_windows_says_once_that_the_default_device_has_changed(void)
{
    ka_output* out = NULL;
    CHECK(ka_output_create(KA_BACKEND_DEVICE, &out) == KA_OK);
    if (!out) return;
    IMMNotificationClient* client = (IMMNotificationClient*)ka_output_device_watch(out);
    CHECK(client != NULL);
    if (client) {
        EDataFlow flows[] = { eRender, eCapture, eAll };
        ERole roles[] = { eConsole, eMultimedia, eCommunications };
        for (int f = 0; f < 3; f++)
            for (int r = 0; r < 3; r++) {
                CHECK(IMMNotificationClient_OnDefaultDeviceChanged(client, flows[f], roles[r], L"{another}") == S_OK);
                ka_output_wake(out);
                CHECK(ka_output_wait_events(out) == (f + r == 0 ? KA_EVENT_WAKE | KA_EVENT_DEFAULT_CHANGED : KA_EVENT_WAKE));
            }
    }
    ka_output_destroy(out);
}

/* A Windows with one device, which is there or not. Nobody owns it, so nothing is counted. */
static volatile LONG g_isThere;
static wchar_t g_askedFor[64];
static HRESULT STDMETHODCALLTYPE fake_query(IMMDevice* self, REFIID iid, void** object) { (void)self; (void)iid; *object = NULL; return E_NOINTERFACE; }
static ULONG STDMETHODCALLTYPE fake_count(IMMDevice* self) { (void)self; return 1; }
static HRESULT STDMETHODCALLTYPE fake_state(IMMDevice* self, DWORD* state)
{
    (void)self;
    *state = g_isThere ? DEVICE_STATE_ACTIVE : DEVICE_STATE_UNPLUGGED;
    return S_OK;
}
static IMMDeviceVtbl g_fakeDeviceCalls = { .QueryInterface = fake_query, .AddRef = fake_count, .Release = fake_count, .GetState = fake_state };
static IMMDevice g_fakeDevice = { &g_fakeDeviceCalls };
static HRESULT STDMETHODCALLTYPE fake_get_device(IMMDeviceEnumerator* self, LPCWSTR id, IMMDevice** device)
{
    (void)self;
    wcsncpy_s(g_askedFor, 64, id, _TRUNCATE);
    *device = &g_fakeDevice;
    return S_OK;
}
static IMMDeviceEnumeratorVtbl g_fakeEnumeratorCalls = { .GetDevice = fake_get_device };
static IMMDeviceEnumerator g_fakeEnumerator = { &g_fakeEnumeratorCalls };

static uint32_t events_so_far(ka_output* out)
{
    ka_output_wake(out);
    return ka_output_wait_events(out) & ~(uint32_t)KA_EVENT_WAKE;
}

static void unplug_after_100_ms(void* user)
{
    (void)user;
    Sleep(100);
    InterlockedExchange(&g_isThere, 0);
}

/* What Windows and miniaudio call when a device goes. The device that is open is miniaudio's null one, whose name is asked for as Windows's would be. */
static void test_windows_says_that_the_open_device_has_gone_and_an_error_waits_for_that(void)
{
    ka_output *com = NULL, *out = NULL; /* the first only keeps COM there */
    uint32_t rate = 0;
    CHECK(ka_output_create(KA_BACKEND_DEVICE, &com) == KA_OK);
    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
    if (!com || !out) return;
    ka_output_watch_devices(out, ma_backend_wasapi);
    IMMNotificationClient* client = (IMMNotificationClient*)ka_output_device_watch(out);
    CHECK(client != NULL);
    if (!client) return;
    IMMDeviceEnumerator** asked = ka_device_watch_enumerator(ka_output_device_watch(out));
    IMMDeviceEnumerator* real = *asked;
    *asked = &g_fakeEnumerator;

    /* It is watched from when it opens. The null device's name is empty. */
    g_isThere = 1;
    wcscpy_s(g_askedFor, 64, L"{none}");
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
    memcpy(ka_output_device(out)->playback.id.wasapi, L"{open}", sizeof L"{open}");
    CHECK(events_so_far(out) == 0);
    CHECK(g_askedFor[0] == 0);
    ka_output_watch_for(out, &ka_output_device(out)->playback.id);
    CHECK(events_so_far(out) == 0);
    CHECK(wcscmp(g_askedFor, L"{open}") == 0);

    /* Only the news makes anybody look, and only the open one's own loss counts. */
    CHECK(IMMNotificationClient_OnDeviceStateChanged(client, L"{another}", DEVICE_STATE_UNPLUGGED) == S_OK);
    CHECK(events_so_far(out) == 0);
    g_isThere = 0;
    CHECK(events_so_far(out) == 0);
    CHECK(IMMNotificationClient_OnDeviceStateChanged(client, L"{open}", DEVICE_STATE_UNPLUGGED) == S_OK);
    CHECK(events_so_far(out) == KA_EVENT_DEVICE_LOST);
    CHECK(ka_output_has_failed(out));
    CHECK(IMMNotificationClient_OnDeviceRemoved(client, L"{open}") == S_OK);
    CHECK(events_so_far(out) == 0); /* once */

    /* Removed; and one that went while it opened. */
    g_isThere = 1;
    CHECK(ka_output_reopen(out, 0, NULL, 0, &rate) == KA_OK);
    CHECK(events_so_far(out) == 0);
    g_isThere = 0;
    CHECK(IMMNotificationClient_OnDeviceRemoved(client, L"{open}") == S_OK);
    CHECK(events_so_far(out) == KA_EVENT_DEVICE_LOST);
    CHECK(ka_output_reopen(out, 0, NULL, 0, &rate) == KA_OK);
    CHECK(events_so_far(out) == KA_EVENT_DEVICE_LOST);

    /* An error waits for the news. */
    ma_log* log = ma_context_get_log(ka_output_context(out));
    g_isThere = 1;
    CHECK(ka_output_reopen(out, 0, NULL, 0, &rate) == KA_OK);
    CHECK(ka_output_start(out) == KA_OK);
    CHECK(events_so_far(out) == 0);
    thread_start start = { unplug_after_100_ms, NULL };
    ma_log_post(log, MA_LOG_LEVEL_ERROR, "it takes no more");
    test_thread thread = thread_run(&start);
    CHECK(ka_output_wait_events(out) == KA_EVENT_DEVICE_LOST);
    thread_join(thread);

    /* It stays one when the device is still there. */
    g_isThere = 1;
    CHECK(ka_output_reopen(out, 0, NULL, 0, &rate) == KA_OK);
    CHECK(ka_output_start(out) == KA_OK);
    CHECK(events_so_far(out) == 0);
    ma_log_post(log, MA_LOG_LEVEL_ERROR, "its format has changed");
    CHECK(ka_output_wait_events(out) == KA_EVENT_ERROR);

    *asked = real;
    ka_output_destroy(out);
    ka_output_destroy(com);
}

/* A Windows with one device, down to the bytes it is given, so exclusive mode can be tested without taking a real device from anybody. */
static struct {
    WAVEFORMATEXTENSIBLE own;                   /* its default format */
    WORD container, valid;                      /* the deepest it takes */
    DWORD rates[2];                             /* that it takes */
    WORD channels;                              /* likewise */
    HRESULT answer;                             /* to any format, unless S_OK */
    HRESULT opens;                              /* the answer to an attempt to open it */
    DWORD opensAt;                              /* that answer is for this rate only, unless 0 */
    AUDCLNT_SHAREMODE mode;                     /* what it was opened with */
    WAVEFORMATEXTENSIBLE format;
    UINT32 bufferFrames;
    int asked, clients, starts;                 /* formats asked for; clients not released */
    HANDLE event, isFull;                       /* that it wants more; that all fits no more */
    BYTE buffer[24 * 48000];
    BYTE played[24 * 48000];
    UINT32 playedFrames, wantedFrames;
    int goesOn;                                 /* it takes frames also after all it keeps, at the pace of a device */
    int isStuck;                                /* it takes none */
    UINT32 queued, lost;                        /* shared: what waits in its buffer, and what of that a stop took away */
    _Atomic UINT32 takenFrames, heardFrames;    /* it plays one buffer while the next one waits: heard is what is before both */
} g_win;

static HRESULT STDMETHODCALLTYPE win_query(IUnknown* self, REFIID iid, void** object) { (void)self; (void)iid; *object = NULL; return E_NOINTERFACE; }
static ULONG STDMETHODCALLTYPE win_count(IUnknown* self) { (void)self; return 1; }

static HRESULT STDMETHODCALLTYPE client_release_fake(IAudioClient* self) { (void)self; g_win.clients--; return 0; }
static HRESULT STDMETHODCALLTYPE client_supports(IAudioClient* self, AUDCLNT_SHAREMODE mode, const WAVEFORMATEX* format, WAVEFORMATEX** closest)
{
    const WAVEFORMATEXTENSIBLE* wf = (const WAVEFORMATEXTENSIBLE*)format;
    (void)self;
    CHECK(mode == AUDCLNT_SHAREMODE_EXCLUSIVE && closest == NULL);
    g_win.asked++;
    if (g_win.answer != S_OK) return g_win.answer;
    int isRate = format->nSamplesPerSec == g_win.rates[0] || format->nSamplesPerSec == g_win.rates[1];
    int isDepth = format->wBitsPerSample == 16 || (format->wBitsPerSample == g_win.container && wf->Samples.wValidBitsPerSample == g_win.valid);
    return isRate && isDepth && wf->SubFormat.Data1 == WAVE_FORMAT_PCM && format->nChannels == g_win.channels ? S_OK : AUDCLNT_E_UNSUPPORTED_FORMAT;
}
static HRESULT STDMETHODCALLTYPE client_initialise(IAudioClient* self, AUDCLNT_SHAREMODE mode, DWORD flags, REFERENCE_TIME duration, REFERENCE_TIME period, const WAVEFORMATEX* format, LPCGUID session)
{
    (void)self; (void)flags; (void)period; (void)session;
    if (g_win.opens != S_OK && (g_win.opensAt == 0 || g_win.opensAt == format->nSamplesPerSec)) return g_win.opens;
    g_win.mode = mode;
    g_win.format = *(const WAVEFORMATEXTENSIBLE*)format;
    g_win.bufferFrames = (UINT32)(duration * format->nSamplesPerSec / 10000000);
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE client_mix_format(IAudioClient* self, WAVEFORMATEX** format)
{
    (void)self;
    *format = (WAVEFORMATEX*)CoTaskMemAlloc(sizeof g_win.own);
    memcpy(*format, &g_win.own, sizeof g_win.own);
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE client_buffer_size(IAudioClient* self, UINT32* frames) { (void)self; *frames = g_win.bufferFrames; return S_OK; }
/* Time passes here in shared mode: whenever somebody asks how full the buffer is, or finds no room in it, a third of it is played. */
static void play_shared(void)
{
    UINT32 period = g_win.bufferFrames / 3;
    sleep_ms(1);
    g_win.queued -= g_win.queued < period ? g_win.queued : period;
    SetEvent(g_win.event);
}
static HRESULT STDMETHODCALLTYPE client_padding(IAudioClient* self, UINT32* frames)
{
    (void)self;
    *frames = g_win.queued;
    if (g_win.queued) play_shared();
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE client_start(IAudioClient* self) { (void)self; g_win.starts++; return S_OK; }
static HRESULT STDMETHODCALLTYPE client_stop(IAudioClient* self) { (void)self; g_win.lost += g_win.queued; g_win.queued = 0; return S_OK; }
static HRESULT STDMETHODCALLTYPE client_set_event(IAudioClient* self, HANDLE event) { (void)self; g_win.event = event; return S_OK; }

static HRESULT STDMETHODCALLTYPE render_get(IAudioRenderClient* self, UINT32 frames, BYTE** data)
{
    (void)self;
    CHECK(frames * g_win.format.Format.nBlockAlign <= sizeof g_win.buffer);
    if (g_win.mode == AUDCLNT_SHAREMODE_SHARED && g_win.queued + frames > g_win.bufferFrames) {
        play_shared();
        return AUDCLNT_E_BUFFER_TOO_LARGE;
    }
    *data = g_win.buffer;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE render_release(IAudioRenderClient* self, UINT32 frames, DWORD flags)
{
    (void)self; (void)flags;
    UINT32 size = g_win.format.Format.nBlockAlign, left = g_win.wantedFrames - g_win.playedFrames;
    UINT32 taken = frames < left ? frames : left;
    memcpy(g_win.played + (size_t)g_win.playedFrames * size, g_win.buffer, (size_t)taken * size);
    g_win.playedFrames += taken;
    g_win.takenFrames += frames;
    if (g_win.playedFrames == g_win.wantedFrames) SetEvent(g_win.isFull);
    if (g_win.mode == AUDCLNT_SHAREMODE_SHARED) {
        g_win.queued += frames;
        return S_OK;
    }
    if (g_win.isStuck) return S_OK;
    if (g_win.goesOn) sleep_ms(1);
    if (g_win.goesOn || g_win.playedFrames < g_win.wantedFrames) {
        g_win.heardFrames = g_win.takenFrames - frames; /* the event says so: the buffer before this one is over */
        SetEvent(g_win.event);
    }
    return S_OK;
}
static IAudioRenderClientVtbl g_renderCalls = {
    .QueryInterface = (void*)win_query, .AddRef = (void*)win_count, .Release = (void*)win_count, .GetBuffer = render_get, .ReleaseBuffer = render_release
};
static IAudioRenderClient g_render = { &g_renderCalls };
static HRESULT STDMETHODCALLTYPE client_service(IAudioClient* self, REFIID iid, void** service) { (void)self; (void)iid; *service = &g_render; return S_OK; }

static IAudioClientVtbl g_clientCalls = {
    .QueryInterface = (void*)win_query, .AddRef = (void*)win_count, .Release = (void*)client_release_fake,
    .Initialize = client_initialise, .GetBufferSize = client_buffer_size, .GetCurrentPadding = client_padding,
    .IsFormatSupported = client_supports, .GetMixFormat = client_mix_format, .Start = client_start, .Stop = client_stop, .Reset = client_stop,
    .SetEventHandle = client_set_event, .GetService = client_service
};
static IAudioClient g_client = { &g_clientCalls };

static HRESULT STDMETHODCALLTYPE store_get(IPropertyStore* self, const PROPERTYKEY* key, PROPVARIANT* value)
{
    (void)self;
    if (key->pid == 0) { /* its default format; else its name */
        value->vt = VT_BLOB;
        value->blob.cbSize = sizeof g_win.own;
        value->blob.pBlobData = (BYTE*)CoTaskMemAlloc(sizeof g_win.own);
        memcpy(value->blob.pBlobData, &g_win.own, sizeof g_win.own);
    } else {
        value->vt = VT_LPWSTR;
        value->pwszVal = (LPWSTR)CoTaskMemAlloc(sizeof L"Fake");
        memcpy(value->pwszVal, L"Fake", sizeof L"Fake");
    }
    return S_OK;
}
static IPropertyStoreVtbl g_storeCalls = { .QueryInterface = (void*)win_query, .AddRef = (void*)win_count, .Release = (void*)win_count, .GetValue = store_get };
static IPropertyStore g_store = { &g_storeCalls };

static HRESULT STDMETHODCALLTYPE device_activate(IMMDevice* self, REFIID iid, DWORD context, PROPVARIANT* parameters, void** object)
{
    (void)self; (void)iid; (void)context; (void)parameters;
    g_win.clients++;
    *object = &g_client;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE device_store(IMMDevice* self, DWORD access, IPropertyStore** store) { (void)self; (void)access; *store = &g_store; return S_OK; }
static HRESULT STDMETHODCALLTYPE device_id(IMMDevice* self, LPWSTR* id)
{
    (void)self;
    *id = (LPWSTR)CoTaskMemAlloc(sizeof L"{fake}");
    memcpy(*id, L"{fake}", sizeof L"{fake}");
    return S_OK;
}
static IMMDeviceVtbl g_winDeviceCalls = {
    .QueryInterface = fake_query, .AddRef = fake_count, .Release = fake_count, .GetState = fake_state,
    .Activate = device_activate, .OpenPropertyStore = device_store, .GetId = device_id
};
static IMMDevice g_winDevice = { &g_winDeviceCalls };
static HRESULT STDMETHODCALLTYPE enumerator_get(IMMDeviceEnumerator* self, LPCWSTR id, IMMDevice** device) { (void)self; (void)id; *device = &g_winDevice; return S_OK; }
static HRESULT STDMETHODCALLTYPE enumerator_default(IMMDeviceEnumerator* self, EDataFlow flow, ERole role, IMMDevice** device) { (void)self; (void)flow; (void)role; *device = &g_winDevice; return S_OK; }
static HRESULT STDMETHODCALLTYPE enumerator_register(IMMDeviceEnumerator* self, IMMNotificationClient* client) { (void)self; (void)client; return S_OK; }
static IMMDeviceEnumeratorVtbl g_winEnumeratorCalls = {
    .QueryInterface = (void*)win_query, .AddRef = (void*)win_count, .Release = (void*)win_count, .GetDevice = enumerator_get, .GetDefaultAudioEndpoint = enumerator_default,
    .RegisterEndpointNotificationCallback = enumerator_register, .UnregisterEndpointNotificationCallback = enumerator_register
};
static IMMDeviceEnumerator g_winEnumerator = { &g_winEnumeratorCalls };
static HRESULT WINAPI create_fake(REFCLSID class, LPUNKNOWN outer, DWORD context, REFIID iid, LPVOID* object)
{
    (void)class; (void)outer; (void)context; (void)iid;
    *object = &g_winEnumerator;
    return S_OK;
}

static IMMDeviceEnumerator* g_realEnumerator;

/* An output for which that is Windows. No call of it reaches a real device. */
static ka_output* create_on_fake_windows(void)
{
    ka_output* out = NULL;
    CHECK(ka_output_create(KA_BACKEND_DEVICE, &out) == KA_OK);
    if (!out) return NULL;
    if (ka_output_context(out)->backend != ma_backend_wasapi) { /* a computer without it */
        ka_output_destroy(out);
        return NULL;
    }
    ka_output_context(out)->win32.CoCreateInstance = (ma_proc)create_fake;
    IMMDeviceEnumerator** asked = ka_device_watch_enumerator(ka_output_device_watch(out));
    g_realEnumerator = *asked;
    *asked = &g_winEnumerator;
    memset(&g_win, 0, sizeof g_win);
    g_isThere = 1;
    g_win.isFull = CreateEventW(NULL, FALSE, FALSE, NULL);
    g_win.own.Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
    g_win.own.Format.nChannels = 2;
    g_win.own.Format.nSamplesPerSec = 48000;
    g_win.own.Format.wBitsPerSample = 16;
    g_win.own.Format.nBlockAlign = 4;
    g_win.own.Format.nAvgBytesPerSec = 4 * 48000;
    g_win.own.Format.cbSize = 22;
    g_win.own.Samples.wValidBitsPerSample = 16;
    g_win.own.dwChannelMask = 3;
    g_win.own.SubFormat.Data1 = WAVE_FORMAT_PCM; /* {00000001-0000-0010-8000-00aa00389b71} */
    g_win.own.SubFormat.Data3 = 0x10;
    memcpy(g_win.own.SubFormat.Data4, "\x80\x00\x00\xaa\x00\x38\x9b\x71", 8);
    g_win.container = 32;
    g_win.valid = 24;
    g_win.rates[0] = 48000;
    g_win.rates[1] = 44100;
    g_win.channels = 2;
    return out;
}

static void destroy_on_fake_windows(ka_output* out)
{
    ka_output_close(out);
    CHECK(g_win.clients == 0);
    *ka_device_watch_enumerator(ka_output_device_watch(out)) = g_realEnumerator;
    ka_output_destroy(out);
    CloseHandle(g_win.isFull);
}

/* Sample i of what Windows was given, in units of its depth. */
static int32_t win_sample(int i)
{
    const BYTE* at = g_win.played + (size_t)i * g_win.format.Format.wBitsPerSample / 8;
    switch (g_win.format.Format.wBitsPerSample) {
    case 16: return *(const int16_t*)at;
    case 24: return (int32_t)((uint32_t)at[0] << 8 | (uint32_t)at[1] << 16 | (uint32_t)at[2] << 24) >> 8;
    default: return *(const int32_t*)at >> (g_win.format.Samples.wValidBitsPerSample == 24 ? 8 : 0);
    }
}

static void test_windows_gets_every_sample_unchanged_in_exclusive_mode(void)
{
    enum { FRAMES = 6000 };
    static float frames[2 * FRAMES];
    static int32_t source[2 * FRAMES];
    /* The last ones take no stereo: the sound is on the front speakers, and nothing on the others. */
    const struct { WORD container, valid; int bits; WORD channels; } depths[] = {
        { 32, 32, 24, 2 }, { 32, 24, 24, 2 }, { 32, 24, 16, 2 }, { 24, 24, 24, 2 }, { 16, 16, 16, 2 },
        { 32, 32, 24, 6 }, { 32, 24, 24, 6 }, { 32, 24, 16, 6 }, { 24, 24, 24, 6 }, { 16, 16, 16, 8 }
    };
    for (int d = 0; d < 10; d++) {
        ka_output* out = create_on_fake_windows();
        uint32_t rate = 0;
        if (!out) return;
        g_win.container = depths[d].container;
        g_win.valid = depths[d].valid;
        WORD channels = g_win.channels = g_win.own.Format.nChannels = depths[d].channels;
        g_win.own.dwChannelMask = channels == 2 ? 3 : channels == 6 ? 0x3F : 0x63F;
        int32_t full = 1 << (depths[d].bits - 1);
        uint32_t random = 5;
        for (int i = 0; i < 2 * FRAMES; i++) {
            source[i] = i % 7 == 0 ? full - 1 : i % 7 == 3 ? -full : (int32_t)(next_random(&random) % (2u * (uint32_t)full)) - full;
            frames[i] = (float)((double)source[i] / full);
        }
        CHECK(ka_output_open(out, 2, 44100, "{fake}", 1, &rate) == KA_OK);
        CHECK(rate == 44100);
        CHECK(g_win.mode == AUDCLNT_SHAREMODE_EXCLUSIVE);
        CHECK(g_win.format.Format.nSamplesPerSec == 44100);
        CHECK(g_win.format.Format.wBitsPerSample == depths[d].container);
        CHECK(g_win.format.Samples.wValidBitsPerSample == depths[d].valid);
        CHECK(ka_output_write(out, 0, frames, FRAMES) == FRAMES);
        g_win.wantedFrames = FRAMES;
        CHECK(ka_output_start(out) == KA_OK);
        CHECK(WaitForSingleObject(g_win.isFull, 5000) == WAIT_OBJECT_0);
        int changed = 0, scale = depths[d].valid - depths[d].bits;
        CHECK(g_win.format.Format.nChannels == channels && g_win.format.dwChannelMask == g_win.own.dwChannelMask);
        for (int i = 0; i < FRAMES; i++)
            for (int c = 0; c < channels; c++) changed += win_sample(i * channels + c) != (c < 2 ? source[2 * i + c] * (1 << scale) : 0);
        CHECK(changed == 0);

        /* The device stays this output's while it is stopped. */
        CHECK(ka_output_stop(out) == KA_OK);
        CHECK(g_win.clients == 1);
        CHECK(ka_output_start(out) == KA_OK);
        CHECK(g_win.starts == 2);
        ka_output_close(out);
        CHECK(g_win.clients == 0);
        destroy_on_fake_windows(out);
    }
}

static int wait_until_silenced(ka_output* out, int ms)
{
    ULONGLONG until = GetTickCount64() + (ULONGLONG)ms;
    while (GetTickCount64() < until && !ka_output_is_silenced(out)) sleep_ms(1);
    return ka_output_is_silenced(out);
}

/* What a stopped or closed device had not played yet is lost: then the end of a fade, or of a file, must be before that. */
static void test_windows_has_played_the_end_of_the_sound_when_an_exclusive_device_stops(void)
{
    enum { FRAMES = 20000 };
    static float frames[2 * FRAMES];
    for (int i = 0; i < 2 * FRAMES; i++) frames[i] = 0.5f;
    for (int closes = 0; closes < 2; closes++) {
        for (int atEnd = 0; atEnd < 2; atEnd++) {
            ka_output* out = create_on_fake_windows();
            uint32_t rate = 0;
            if (!out) return;
            g_win.goesOn = 1;
            g_win.wantedFrames = 120000;
            uint32_t length = atEnd ? 5000 : FRAMES;
            CHECK(ka_output_open(out, 2, 44100, "{fake}", 1, &rate) == KA_OK);
            CHECK(ka_output_write(out, 0, frames, length) == length);
            ka_output_end_of_stream(out, 0, 1);
            CHECK(ka_output_start(out) == KA_OK);
            for (int ms = 0; ms < 5000 && ka_output_frames_consumed(out) < 5000; ms++) sleep_ms(1);
            if (!atEnd) ka_output_fade_out(out, 80);
            for (int ms = 0; ms < 5000 && !atEnd && !ka_output_is_faded_out(out); ms++) sleep_ms(1);
            ka_output_silence(out);
            CHECK(wait_until_silenced(out, 5000));
            uint32_t heard = g_win.heardFrames; /* before the stop, which may give the device another buffer */
            int unsaid = 0;
            for (int64_t ticks = ka_output_ticks(out); ka_output_ticks(out) < ticks + 30; ) unsaid += !ka_output_is_silenced(out);
            CHECK(unsaid == 0); /* it stays so, also while the device takes more */
            if (closes) ka_output_close(out);
            else CHECK(ka_output_stop(out) == KA_OK);

            uint32_t sounding = 0; /* the frames up to the last one that isn't silent */
            for (uint32_t i = 0; i < g_win.playedFrames; i++) if (win_sample((int)(2 * i)) != 0) sounding = i + 1;
            CHECK(g_win.playedFrames < g_win.wantedFrames);
            CHECK(sounding >= 5000 || !atEnd);
            CHECK(sounding > 0 && sounding <= heard);
            destroy_on_fake_windows(out);
        }
    }

    /* A device that is stuck never gets there, and one that failed has nothing to wait for. */
    ka_output* out = create_on_fake_windows();
    uint32_t rate = 0;
    g_win.isStuck = 1;
    g_win.wantedFrames = 120000;
    CHECK(ka_output_open(out, 2, 44100, "{fake}", 1, &rate) == KA_OK);
    CHECK(ka_output_write(out, 0, frames, FRAMES) == FRAMES);
    CHECK(ka_output_start(out) == KA_OK);
    for (int ms = 0; ms < 5000 && ka_output_frames_consumed(out) == 0; ms++) sleep_ms(1); /* else all it has is silence */
    ka_output_silence(out);
    CHECK(!wait_until_silenced(out, 200));
    CHECK(ka_output_ticks(out) == 6 && g_win.takenFrames == 2 * g_win.bufferFrames); /* three calls for each buffer: miniaudio keeps none back */
    g_isThere = 0;
    ka_output_watch_for(out, &ka_output_device(out)->playback.id);
    CHECK(ka_output_wait_events(out) & KA_EVENT_DEVICE_LOST);
    CHECK(ka_output_is_silenced(out));
    destroy_on_fake_windows(out);
}

/* The highest step from one frame to the next in what was heard; with one that isn't silent at the end, that is a step too. */
static int32_t highest_step(uint32_t from)
{
    int32_t highest = 0, before = win_sample((int)(2 * from));
    for (uint32_t i = from + 1; i <= g_win.playedFrames; i++) {
        int32_t now = i < g_win.playedFrames ? win_sample((int)(2 * i)) : 0;
        if (abs(now - before) > highest) highest = abs(now - before);
        before = now;
    }
    return highest;
}

/* In shared mode too everything is heard: the last frame of a file, and the 5 ms in which a pause without a longer fade falls silent. */
static void test_windows_has_played_the_end_of_the_sound_when_a_shared_device_stops(void)
{
    enum { FRAMES = 20000 };
    static float frames[2 * FRAMES];
    for (int i = 0; i < 2 * FRAMES; i++) frames[i] = 0.5f;
    for (int round = 0; round < 40; round++) { /* the stop comes at another moment each time */
        int closes = round & 1, atEnd = round & 2;
        uint32_t rate = 0, length = atEnd ? 5000 + (uint32_t)round * 7 : FRAMES;
        ka_output* out = create_on_fake_windows();
        if (!out) return;
        g_win.wantedFrames = 40000;
        CHECK(ka_output_open(out, 2, 0, "{fake}", 0, &rate) == KA_OK);
        CHECK(ka_output_write(out, 0, frames, length) == length);
        ka_output_end_of_stream(out, 0, 1);
        CHECK(ka_output_start(out) == KA_OK);
        for (int ms = 0; ms < 5000 && ka_output_frames_consumed(out) < 5000; ms++) sleep_ms(1);
        for (int ms = 0; atEnd && ms < 5000 && ka_output_frames_consumed(out) < length; ms++) yield_now();
        if (!atEnd) ka_output_fade_out(out, 0);
        while (!atEnd && !ka_output_is_faded_out(out)) yield_now();
        ka_output_silence(out);
        ULONGLONG until = GetTickCount64() + 5000;
        while (!ka_output_is_silenced(out) && GetTickCount64() < until) yield_now();
        CHECK(ka_output_is_silenced(out));
        if (closes) ka_output_close(out);
        else CHECK(ka_output_stop(out) == KA_OK);

        uint32_t sounding = 0;
        for (uint32_t i = 0; i < g_win.playedFrames; i++) if (win_sample((int)(2 * i)) != 0) sounding = i + 1;
        CHECK(g_win.lost == 0);
        CHECK(g_win.playedFrames < g_win.wantedFrames);
        if (atEnd) CHECK(sounding == length); /* it starts with the sound, so a frame's place says which one it is */
        else CHECK(highest_step(0) < 200); /* 16384 in 240 frames is 68 for each */
        destroy_on_fake_windows(out);
    }
}

static void test_windows_says_why_a_device_is_not_had_exclusively(void)
{
    ka_output* out = create_on_fake_windows();
    uint32_t rate = 0;
    if (!out) return;

    /* Without the rate it runs at its own, still in the deepest format, and miniaudio converts nothing. */
    CHECK(ka_output_open(out, 2, 96000, "{fake}", 1, &rate) == KA_OK);
    CHECK(rate == 48000);
    CHECK(g_win.format.Format.nSamplesPerSec == 48000);
    CHECK(g_win.format.Format.wBitsPerSample == 32);
    CHECK(ka_output_device(out)->playback.internalSampleRate == ka_output_device(out)->sampleRate);

    /* More speakers than the sound has channels: stereo if the device takes that, else as it is. */
    g_win.own.Format.nChannels = 6;
    g_win.own.dwChannelMask = 0x3F;
    CHECK(ka_output_reopen(out, 44100, "{fake}", 1, &rate) == KA_OK);
    CHECK(g_win.format.Format.nChannels == 2 && g_win.format.dwChannelMask == 3);
    g_win.channels = 6;
    CHECK(ka_output_reopen(out, 44100, "{fake}", 1, &rate) == KA_OK);
    CHECK(rate == 44100);
    CHECK(g_win.format.Format.nChannels == 6 && g_win.format.dwChannelMask == 0x3F);
    const DWORD masks[] = { 0, 0x3C, 0x3E }; /* nobody knows where the front speakers are, or one is missing */
    for (int i = 0; i < 3; i++) {
        g_win.own.dwChannelMask = masks[i];
        CHECK(ka_output_open(out, 2, 44100, "{fake}", 1, &rate) == KA_ERROR_EXCLUSIVE_REFUSED);
    }
    g_win.own.dwChannelMask = 0x3F;

    /* Its own rate instead of the one asked for only when it says that it doesn't have that. */
    g_win.opensAt = 44100;
    g_win.opens = AUDCLNT_E_UNSUPPORTED_FORMAT;
    CHECK(ka_output_open(out, 2, 44100, "{fake}", 1, &rate) == KA_OK);
    CHECK(rate == 48000);
    g_win.opens = E_FAIL;
    CHECK(ka_output_open(out, 2, 44100, "{fake}", 1, &rate) == KA_ERROR_EXCLUSIVE_REFUSED);
    CHECK(g_win.clients == 0);
    g_win.opensAt = 0;

    const struct { HRESULT answer, opens; int isThere; int result; } cases[] = {
        { AUDCLNT_E_DEVICE_IN_USE, S_OK, 1, KA_ERROR_DEVICE_IN_USE },
        { S_OK, AUDCLNT_E_DEVICE_IN_USE, 1, KA_ERROR_DEVICE_IN_USE },
        { AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED, S_OK, 1, KA_ERROR_EXCLUSIVE_REFUSED },
        { S_OK, AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED, 1, KA_ERROR_EXCLUSIVE_REFUSED },
        { AUDCLNT_E_UNSUPPORTED_FORMAT, S_OK, 1, KA_ERROR_EXCLUSIVE_REFUSED },
        { S_OK, E_ACCESSDENIED, 1, KA_ERROR_EXCLUSIVE_REFUSED },
        { AUDCLNT_E_DEVICE_INVALIDATED, S_OK, 1, KA_ERROR_NO_DEVICE },
        { AUDCLNT_E_UNSUPPORTED_FORMAT, S_OK, 0, KA_ERROR_NO_DEVICE },
        { AUDCLNT_E_SERVICE_NOT_RUNNING, S_OK, 1, KA_ERROR_NO_DEVICE }, /* nor does shared mode work then */
        { S_OK, AUDCLNT_E_ENDPOINT_CREATE_FAILED, 1, KA_ERROR_EXCLUSIVE_REFUSED }, /* the mixer may still play there */
        { S_OK, AUDCLNT_E_BUFFER_SIZE_ERROR, 1, KA_ERROR_EXCLUSIVE_REFUSED },
    };
    for (int i = 0; i < (int)(sizeof cases / sizeof cases[0]); i++) {
        g_win.answer = cases[i].answer;
        g_win.opens = cases[i].opens;
        g_isThere = cases[i].isThere;
        CHECK(ka_output_open(out, 2, 44100, "{fake}", 1, &rate) == cases[i].result);
        CHECK(g_win.clients == 0);
    }

    /* Shared mode never asks the device about exclusive mode, and takes the device as it is. */
    g_win.answer = g_win.opens = S_OK;
    g_isThere = 1;
    g_win.asked = 0;
    CHECK(ka_output_open(out, 2, 0, "{fake}", 0, &rate) == KA_OK);
    CHECK(rate == 48000);
    CHECK(g_win.asked == 0);
    CHECK(g_win.mode == AUDCLNT_SHAREMODE_SHARED);
    CHECK(memcmp(&g_win.format, &g_win.own, sizeof g_win.own) == 0);
    destroy_on_fake_windows(out);
}

static void test_windows_goes_on_in_shared_mode_when_exclusive_mode_is_denied(void)
{
    const HRESULT answers[] = { AUDCLNT_E_DEVICE_IN_USE, AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED };
    ka_output* out = create_on_fake_windows();
    uint32_t rate = 0;
    if (!out) return;

    for (int i = 0; i < 2; i++) {
        g_win.answer = S_OK;
        CHECK(ka_output_open(out, 2, 44100, "{fake}", 1, &rate) == KA_OK);
        ka_output_play_deck(out, 1);
        ka_output_fade_out(out, 0);
        g_win.answer = answers[i];
        CHECK(ka_output_reopen(out, 48000, "{fake}", 1, &rate) == (i ? KA_ERROR_EXCLUSIVE_REFUSED : KA_ERROR_DEVICE_IN_USE));
        CHECK(ka_output_start(out) == KA_ERROR_NOT_OPEN);

        CHECK(ka_output_reopen(out, 0, "{fake}", 0, &rate) == KA_OK);
        CHECK(rate == 48000);
        CHECK(g_win.mode == AUDCLNT_SHAREMODE_SHARED);
        CHECK(ka_output_playing_deck(out) == 1);
        CHECK(ka_output_is_faded_out(out)); /* as it was before both */
    }

    /* A device that another program has exclusively can't be shared either. */
    g_win.answer = g_win.opens = AUDCLNT_E_DEVICE_IN_USE;
    CHECK(ka_output_open(out, 2, 44100, "{fake}", 1, &rate) == KA_ERROR_DEVICE_IN_USE);
    CHECK(ka_output_open(out, 2, 0, "{fake}", 0, &rate) == KA_ERROR_NO_DEVICE);
    destroy_on_fake_windows(out);
}
#endif

static void test_a_lost_device_takes_no_more_frames_and_holds_nobody_up(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    static float frames[2 * 4800], heard[2 * 480], silence[2 * 480];
    fill_sequence(frames, 1, 4800, 2);
    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
    CHECK(ka_output_write(out, 0, frames, 4800) == 4800);
    ma_device* device = ka_output_device(out);
    int64_t ticks = ka_output_ticks(out);
    device->onData(device, heard, NULL, 480);
    CHECK(ka_output_ticks(out) == ticks + 1);

    CHECK(ka_output_start(out) == KA_OK);
    ma_device_notification stopped;
    memset(&stopped, 0, sizeof stopped);
    stopped.pDevice = device;
    stopped.type = ma_device_notification_type_stopped;
    device->onNotification(&stopped);
    CHECK(ka_output_wait_events(out) == KA_EVENT_DEVICE_LOST);
    sleep_ms(50); /* a callback under way may still have taken some */
    uint64_t position = ka_output_read_position(out, 0);
    ticks = ka_output_ticks(out);
    for (int ms = 0; ms < 5000 && ka_output_ticks(out) == ticks; ms += 5) sleep_ms(5); /* the device goes on asking */
    CHECK(ka_output_ticks(out) != ticks);
    CHECK(ka_output_read_position(out, 0) == position);
    ka_output_silence(out);
    CHECK(ka_output_is_silenced(out));
    CHECK(ka_output_reopen(out, 0, NULL, 0, &rate) == KA_OK);
    CHECK(!ka_output_has_failed(out));
    memset(heard, 1, sizeof heard);
    device->onData(device, heard, NULL, 480);
    CHECK(memcmp(heard, silence, sizeof heard) == 0); /* nothing was written yet */
    ka_output_destroy(out);
}

/* Core Audio: miniaudio reroutes, and only its state says that the stream did not start again. */
static void test_a_stream_that_does_not_start_on_the_new_default_device_is_lost(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
    CHECK(ka_output_start(out) == KA_OK);
    ma_device* device = ka_output_device(out);
    ma_device_notification moved;
    memset(&moved, 0, sizeof moved);
    moved.pDevice = device;
    moved.type = ma_device_notification_type_rerouted;
    device->onNotification(&moved);
    CHECK(ka_output_wait_events(out) == KA_EVENT_DEFAULT_CHANGED);
    device->state.value = ma_device_state_stopped;
    device->onNotification(&moved);
    CHECK(ka_output_wait_events(out) == KA_EVENT_DEVICE_LOST);
    device->state.value = ma_device_state_started;
    ka_output_destroy(out);
}

static int g_wokenByStop;
static ma_result wake_up(ma_device* device) { (void)device; g_wokenByStop++; return MA_SUCCESS; }

/* A thread that waits for a device that has gone is woken by a stop only. */
static void test_closing_a_running_device_wakes_its_thread(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    CHECK(ka_output_create(KA_BACKEND_NULL, &out) == KA_OK);
    ka_output_context(out)->callbacks.onDeviceDataLoopWakeup = wake_up;
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
    CHECK(ka_output_start(out) == KA_OK);
    ka_output_close(out);
    CHECK(g_wokenByStop == 1);
    ka_output_destroy(out);
}

static void test_events_reach_the_waiting_thread_with_their_message(void)
{
    ka_output* out = NULL;
    uint32_t rate = 0;
    char message[64];
    CHECK(ka_output_create(KA_BACKEND_CAPTURE, &out) == KA_OK);
    CHECK(ka_output_open(out, 2, 48000, NULL, 0, &rate) == KA_OK);
    CHECK(ka_output_start(out) == KA_OK);
    CHECK(ka_output_capture_raise(out, KA_EVENT_DEVICE_LOST, "gone") == KA_OK);
    CHECK(ka_output_wait_events(out) == KA_EVENT_DEVICE_LOST);
    CHECK(ka_output_error_message(out, message, sizeof message) == 4);
    CHECK(strcmp(message, "gone") == 0);
    CHECK(ka_output_has_failed(out));
    CHECK(ka_output_capture_raise(out, KA_EVENT_DEFAULT_CHANGED, NULL) == KA_OK);
    CHECK(ka_output_wait_events(out) == KA_EVENT_DEFAULT_CHANGED);
    CHECK(ka_output_reopen(out, 48000, NULL, 0, &rate) == KA_OK);
    CHECK(!ka_output_has_failed(out));
    ka_output_wake(out);
    CHECK(ka_output_wait_events(out) == KA_EVENT_WAKE);
    ka_output_destroy(out);
}

int main(void)
{
    test_ring_wraps_around_without_losing_or_reordering_frames();
    test_ring_is_correct_with_one_producer_and_one_consumer_running_concurrently();
    test_a_ring_changes_its_length_without_losing_a_frame();
    test_a_full_ring_that_is_to_be_shorter_still_takes_a_flush();
    test_a_ring_changes_its_length_while_it_is_read();
    test_flush_drops_exactly_the_frames_written_before_it();
    test_read_position_counts_frames_read_and_frames_dropped_by_a_flush();
    test_flushed_frames_free_their_space_for_the_frames_after_the_flush();
    test_a_flush_hands_over_its_replacement_even_when_the_ring_is_full();
    test_a_read_at_any_moment_of_a_flush_with_a_replacement_is_full();
    test_a_read_during_a_flush_gives_the_old_frames_to_the_last_and_goes_on_with_the_new();
    test_a_resize_frees_the_old_memory_only_after_the_read_that_uses_it();
    test_flushes_never_hand_the_consumer_torn_or_stale_frames();
    test_discard_empties_the_ring_while_no_consumer_runs();
    test_a_gain_takes_its_target_without_a_lock_and_ramps_across_reads();
    test_a_fade_takes_its_request_without_a_lock_and_ends_in_the_middle_of_a_read();
    test_an_equaliser_takes_whole_curves_without_a_lock_however_fast_they_change();
    test_an_equaliser_forgets_what_has_decayed_and_what_is_not_a_number();
    test_an_equaliser_refuses_what_is_no_curve();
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
    test_an_overlap_fades_one_deck_out_and_the_other_in_and_never_adds_up_to_more_than_one();
    test_an_old_deck_that_ends_sooner_than_expected_is_silent_by_then();
    test_an_old_deck_that_breaks_off_fades_out_with_the_frames_it_has();
    test_an_old_deck_that_goes_on_longer_than_expected_is_silent_when_the_overlap_ends();
    test_an_overlap_asked_for_late_starts_at_once_and_ends_when_it_would_have();
    test_a_deck_that_is_over_before_the_overlap_is_due_is_joined_at_its_end();
    test_an_overlap_taken_back_in_time_does_not_happen();
    test_decks_that_are_heard_together_wait_for_each_other();
    test_a_new_deck_that_is_over_leaves_the_old_one_to_fade_out();
    test_the_volume_and_a_pause_act_on_both_decks_of_an_overlap();
    test_playing_a_deck_ends_the_overlap();
    test_an_overlap_that_is_cut_short_ends_within_5_ms_without_a_click();
    test_a_cut_does_not_wait_for_an_old_deck_that_is_late();
    test_a_deck_that_still_fades_in_fades_out_from_the_level_it_has_reached();
    test_overlaps_never_click_while_the_output_runs();
    test_a_flush_brings_100_ms_to_a_full_deck_at_any_rate();
    test_a_deck_holds_30_s_and_flushes_and_fades_as_before();
    test_a_stream_that_breaks_off_falls_silent_over_its_last_5_ms();
    test_another_device_goes_on_with_the_deck_that_plays_and_without_a_click();
    test_an_overlap_goes_on_at_another_rate_from_the_gains_it_has_reached();
    test_an_overlap_that_is_being_cut_is_over_on_another_device();
    test_a_fade_goes_on_at_another_rate_and_a_hold_stays();
    test_null_backend_lists_its_device_and_opens_it_by_its_id();
    test_the_default_device_has_moved_when_another_one_or_another_rate_is_to_be_played();
    test_a_stream_that_the_system_moves_says_so_and_is_silent_at_another_rate();
    test_a_device_is_opened_at_its_own_rate_and_never_moved_behind_the_host();
    test_an_exclusive_output_plays_integers_and_a_shared_one_floats();
    test_an_output_is_silenced_once_the_device_has_played_what_it_took();
    test_a_running_device_gets_all_the_sound_before_it_stops();
    test_a_list_over_a_dead_connection_is_read_over_a_new_one();
    test_a_lost_device_takes_no_more_frames_and_holds_nobody_up();
    test_a_stream_that_does_not_start_on_the_new_default_device_is_lost();
    test_closing_a_running_device_wakes_its_thread();
#if defined(_WIN32)
    test_windows_says_once_that_the_default_device_has_changed();
    test_windows_says_that_the_open_device_has_gone_and_an_error_waits_for_that();
    test_windows_gets_every_sample_unchanged_in_exclusive_mode();
    test_windows_has_played_the_end_of_the_sound_when_an_exclusive_device_stops();
    test_windows_has_played_the_end_of_the_sound_when_a_shared_device_stops();
    test_windows_says_why_a_device_is_not_had_exclusively();
    test_windows_goes_on_in_shared_mode_when_exclusive_mode_is_denied();
#endif
    test_events_reach_the_waiting_thread_with_their_message();
    if (g_failures) fprintf(stderr, "%d check(s) failed\n", g_failures);
    else printf("all native tests passed\n");
    return g_failures ? 1 : 0;
}

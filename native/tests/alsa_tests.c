/* Exclusive mode on Linux: the wrapper and miniaudio, with stand-ins for the libraries of ALSA and PulseAudio below them.
 * What the wrapper and miniaudio load by name is what this program is linked to, so no real card and no real server is ever reached. */
#include "fake_alsa.h"
#include "fake_pulse.h"
#include "ka_output.h"
#include "kitara_audio.h"

#include <errno.h>
#include <stdio.h>
#include <string.h>
#include <time.h>

static int g_failures = 0;
#define CHECK(condition) do { if (!(condition)) { fprintf(stderr, "%s:%d: %s\n", __FILE__, __LINE__, #condition); g_failures++; } } while (0)

#define CARD "hw:CARD=PCH,DEV=0"
#define SINK "alsa_output.pci-0000_00_1f.3.analog-stereo"

enum { FL = 3, FR = 4, RL = 5, RR = 6, FC = 7, LFE = 8 }; /* ALSA's numbers for the places of the channels */

static void sleep_ms(int ms)
{
    struct timespec t = { ms / 1000, ms % 1000 * 1000000L };
    nanosleep(&t, NULL);
}

/* An output on a computer with one card. With a sound server, that has one output, for the card. */
static ka_output* create(int hasServer)
{
    static const fake_pulse_sink sink = { SINK, "Built-in Audio Analog Stereo", "0", "0" };
    ka_output* out = NULL;
    fake_alsa_reset();
    memset(fake_pulse(), 0, sizeof *fake_pulse());
    fake_pulse()->isRunning = hasServer;
    fake_pulse()->sinks[0] = sink;
    fake_pulse()->sinkCount = 1;
    CHECK(ka_output_create(KA_BACKEND_DEVICE, &out) == KA_OK);
    CHECK(ka_output_context(out)->backend == (hasServer ? ma_backend_pulseaudio : ma_backend_alsa));
    return out;
}

static void destroy(ka_output* out)
{
    ka_output_destroy(out);
    CHECK(fake_alsa()->open == 0);
    CHECK(fake_pulse()->streams == 0);
    CHECK(!fake_alsa()->waited);
    CHECK(!fake_alsa()->isWrittenWithoutWaiting);
}

static uint32_t next_random(uint32_t* state) { *state = *state * 1664525u + 1013904223u; return *state >> 8; }

/* Sample i of what the card was given, in units of its depth. */
static int32_t sample(int i)
{
    const uint8_t* at = fake_alsa()->written;
    switch (fake_alsa()->format) {
    case FAKE_S16: return ((const int16_t*)at)[i];
    case FAKE_S24_3: at += (size_t)i * 3; return (int32_t)((uint32_t)at[0] << 8 | (uint32_t)at[1] << 16 | (uint32_t)at[2] << 24) >> 8;
    case FAKE_S24: return (int32_t)(((const uint32_t*)at)[i] << 8) >> 8; /* a card doesn't look at the highest byte */
    default: return ((const int32_t*)at)[i];
    }
}

/* ---------------------------------------------------------------- the list */

static void test_the_devices_of_the_cards_that_play_are_listed_by_name_without_opening_one(void)
{
    static const fake_alsa_card cards[] = {
        { 2, "Device", "USB Audio Device", { { 0, "USB Audio", 1 } }, 1 },
        { 0, "PCH", "HDA Intel PCH", { { 0, "ALC897 Analog", 1 }, { 2, "ALC897 Alt Analog", 0 }, { 3, "HDMI 0", 1 } }, 3 },
        { 1, "Cam", "HD Webcam", { { 0, "Microphone", 0 } }, 1 },
        { 3, "Plain", "Plain Card", { { 0, "", 1 } }, 1 },
    };
    static const fake_pulse_sink sinks[] = {
        { "alsa_output.usb", "USB Audio Analog Stereo", "2", "0" },
        { SINK, "Built-in Audio Analog Stereo", "0", "0" },
        { "bluez_output.1", "Headset", NULL, NULL },
    };
    static const struct { const char *id, *name; } expected[] = {
        { "hw:CARD=PCH,DEV=0", "HDA Intel PCH, ALC897 Analog" },
        { "hw:CARD=PCH,DEV=3", "HDA Intel PCH, HDMI 0" },
        { "hw:CARD=Device,DEV=0", "USB Audio Device, USB Audio" },
        { "hw:CARD=Plain,DEV=0", "Plain Card" },
    };
    ka_device devices[8];
    ka_output* out = create(1);
    memcpy(fake_alsa()->cards, cards, sizeof cards);
    fake_alsa()->cardCount = 4;
    memcpy(fake_pulse()->sinks, sinks, sizeof sinks);
    fake_pulse()->sinkCount = 3;

    CHECK(ka_list_devices(KA_BACKEND_DEVICE, 1, devices, 8) == 4);
    for (int i = 0; i < 4; i++) {
        CHECK(strcmp(devices[i].id, expected[i].id) == 0);
        CHECK(strcmp(devices[i].name, expected[i].name) == 0);
        CHECK(devices[i].isDefault == (i == 2)); /* what the server's default output is */
    }
    CHECK(ka_list_devices(KA_BACKEND_DEVICE, 1, devices, 1) == 4);
    CHECK(ka_list_devices(KA_BACKEND_DEVICE, 1, NULL, 0) == 4);

    /* Shared mode has the server's, each with the card it is of. */
    CHECK(ka_list_devices(KA_BACKEND_DEVICE, 0, devices, 8) == 3);
    CHECK(strcmp(devices[0].cardId, "hw:CARD=Device,DEV=0") == 0 && strcmp(devices[1].cardId, CARD) == 0);
    CHECK(strcmp(devices[2].id, "bluez_output.1") == 0 && devices[2].cardId[0] == 0);

    /* An output says of all whether they are there. */
    CHECK(ka_output_list_devices(out, devices, 8) == 7);
    CHECK(strcmp(devices[0].id, "alsa_output.usb") == 0 && strcmp(devices[3].id, CARD) == 0);
    memset(devices, 0, sizeof devices);
    CHECK(ka_output_list_devices(out, devices, 4) == 7);
    CHECK(strcmp(devices[3].id, CARD) == 0 && devices[4].id[0] == 0);

    fake_alsa()->cardCount = 0;
    CHECK(ka_list_devices(KA_BACKEND_DEVICE, 1, devices, 8) == 0);
    CHECK(ka_output_list_devices(out, devices, 8) == 3);
    CHECK(fake_alsa()->opened == 0);
    destroy(out);

    /* Without a server ALSA shares the devices itself. Its default one can be anything. */
    out = create(0);
    CHECK(ka_list_devices(KA_BACKEND_DEVICE, 1, devices, 8) == 1);
    CHECK(strcmp(devices[0].id, CARD) == 0 && !devices[0].isDefault);
    CHECK(ka_list_devices(KA_BACKEND_DEVICE, 0, devices, 8) == 2);
    CHECK(strcmp(devices[0].id, "default") == 0 && devices[0].isDefault && strcmp(devices[1].id, ":0,0") == 0);
    CHECK(devices[0].cardId[0] == 0 && strcmp(devices[1].cardId, CARD) == 0);
    CHECK(fake_alsa()->opened == 0);
    destroy(out);
}

/* ---------------------------------------------------------------- the sound */

static void test_a_card_gets_every_sample_unchanged_from_the_first_one_on(void)
{
    enum { FRAMES = 6000 };
    static float frames[2 * FRAMES];
    static int32_t source[2 * FRAMES];
    static const unsigned int map[] = { FL, FR, RL, RR, FC, LFE };
    static const struct { int format, depth; } depths[] = { { FAKE_S32, 32 }, { FAKE_S24_3, 24 }, { FAKE_S24, 24 }, { FAKE_S16, 16 } };
    static const struct { int bits; unsigned int channels; int hasServer; } cases[] = { { 24, 2, 1 }, { 16, 2, 0 }, { 24, 6, 1 }, { 16, 4, 1 } };
    for (int d = 0; d < 4; d++) {
        for (int k = 0; k < 4; k++) {
            int bits = cases[k].bits < depths[d].depth ? cases[k].bits : depths[d].depth;
            unsigned int channels = cases[k].channels;
            ka_output* out = create(cases[k].hasServer);
            uint32_t rate = 0;
            fake_alsa()->formats = 1ull << FAKE_FLOAT;
            for (int less = d; less < 4; less++) fake_alsa()->formats |= 1ull << depths[less].format;
            fake_alsa()->channels = 1u << channels | 1u << 8 | 1u << 1;
            fake_alsa()->map = map;
            fake_alsa()->wantedFrames = FRAMES;
            int32_t full = 1 << (bits - 1);
            uint32_t random = 5;
            for (int i = 0; i < 2 * FRAMES; i++) {
                source[i] = i % 7 == 0 ? full - 1 : i % 7 == 3 ? -full : (int32_t)(next_random(&random) % (2u * (uint32_t)full)) - full;
                frames[i] = (float)((double)source[i] / full);
            }

            CHECK(ka_output_open(out, 2, 44100, CARD, 1, &rate) == KA_OK);
            CHECK(rate == 44100 && fake_alsa()->rate == 44100);
            CHECK(fake_alsa()->format == depths[d].format);
            CHECK(fake_alsa()->openChannels == channels);
            CHECK(strcmp(fake_alsa()->name, CARD) == 0);
            CHECK(fake_alsa()->opened == 1); /* not again, to describe it */
            CHECK(ka_output_write(out, 0, frames, FRAMES) == FRAMES);
            CHECK(ka_output_start(out) == KA_OK);
            for (int ms = 0; ms < 5000 && fake_alsa()->writtenFrames < FRAMES; ms++) sleep_ms(1);
            CHECK(fake_alsa()->writtenFrames >= FRAMES);
            CHECK(!fake_alsa()->startedEmpty);
            int changed = 0, scale = depths[d].depth - bits;
            for (int i = 0; i < FRAMES; i++)
                for (int c = 0; c < (int)channels; c++) changed += sample(i * (int)channels + c) != (c < 2 ? source[2 * i + c] * (1 << scale) : 0);
            CHECK(changed == 0);

            /* It stays this output's while it is stopped. */
            CHECK(ka_output_stop(out) == KA_OK);
            CHECK(fake_alsa()->open == 1);
            CHECK(ka_output_start(out) == KA_OK);
            ka_output_close(out);
            CHECK(fake_alsa()->open == 0);
            destroy(out);
        }
    }
}

static void test_a_card_without_the_rate_runs_at_another_and_miniaudio_converts_nothing(void)
{
    ka_output* out = create(1);
    uint32_t rate = 0;
    fake_alsa()->rates[2] = 192000;
    CHECK(ka_output_open(out, 2, 96000, CARD, 1, &rate) == KA_OK);
    CHECK(rate == 48000 && fake_alsa()->rate == 48000 && fake_alsa()->format == FAKE_S32);
    CHECK(ka_output_device(out)->playback.internalSampleRate == ka_output_device(out)->sampleRate);

    /* The rate goes before the depth. */
    fake_alsa()->rates[3] = 96000;
    fake_alsa()->rateOnlyIn16 = 96000;
    CHECK(ka_output_reopen(out, 96000, CARD, 1, &rate) == KA_OK);
    CHECK(rate == 96000 && fake_alsa()->rate == 96000 && fake_alsa()->format == FAKE_S16);
    CHECK(ka_output_reopen(out, 44100, CARD, 1, &rate) == KA_OK);
    CHECK(rate == 44100 && fake_alsa()->format == FAKE_S32);
    destroy(out);
}

/* ---------------------------------------------------------------- not exclusively */

static void test_a_card_that_is_not_had_exclusively_says_why_at_once(void)
{
    static const struct { int opens, setsUp, result; } errors[] = {
        { EBUSY, 0, KA_ERROR_DEVICE_IN_USE },
        { EAGAIN, 0, KA_ERROR_DEVICE_IN_USE },
        { EACCES, 0, KA_ERROR_EXCLUSIVE_REFUSED },
        { EIO, 0, KA_ERROR_EXCLUSIVE_REFUSED },
        { ENODEV, 0, KA_ERROR_NO_DEVICE },
        { 0, EINVAL, KA_ERROR_EXCLUSIVE_REFUSED },
        { 0, ENODEV, KA_ERROR_NO_DEVICE },
    };
    static const unsigned int withoutFront[] = { RL, RR, FL, FR }, unknown[] = { 0, 0, 0, 0 };
    ka_output* out = create(1);
    uint32_t rate = 0;
    ka_device device;
    for (int i = 0; i < (int)(sizeof errors / sizeof errors[0]); i++) {
        fake_alsa()->opens = errors[i].opens;
        fake_alsa()->setsUp = errors[i].setsUp;
        CHECK(ka_output_open(out, 2, 44100, CARD, 1, &rate) == errors[i].result);
        CHECK(fake_alsa()->open == 0);
        CHECK(!fake_alsa()->waited);
    }
    fake_alsa()->opens = fake_alsa()->setsUp = 0;
    CHECK(ka_output_open(out, 2, 44100, "hw:CARD=Gone,DEV=0", 1, &rate) == KA_ERROR_NO_DEVICE);
    CHECK(ka_output_open(out, 2, 44100, "hw:CARD=PCH,DEV=7", 1, &rate) == KA_ERROR_NO_DEVICE);

    fake_alsa()->formats = 1ull << FAKE_FLOAT;
    CHECK(ka_output_open(out, 2, 44100, CARD, 1, &rate) == KA_ERROR_EXCLUSIVE_REFUSED);
    fake_alsa()->formats = 1ull << FAKE_S16;
    fake_alsa()->channels = 1u << 1;
    CHECK(ka_output_open(out, 2, 44100, CARD, 1, &rate) == KA_ERROR_EXCLUSIVE_REFUSED);

    /* Nobody knows where the front speakers are, or they are elsewhere. */
    fake_alsa()->channels = 1u << 4;
    const unsigned int* maps[] = { NULL, withoutFront, unknown };
    for (int i = 0; i < 3; i++) {
        fake_alsa()->map = maps[i];
        CHECK(ka_output_open(out, 2, 44100, CARD, 1, &rate) == KA_ERROR_EXCLUSIVE_REFUSED);
        CHECK(fake_alsa()->open == 0);
    }

    /* While this output has it, another one is told so. */
    fake_alsa()->channels = 1u << 2;
    CHECK(ka_output_open(out, 2, 44100, CARD, 1, &rate) == KA_OK);
    ka_output* other = NULL;
    CHECK(ka_output_create(KA_BACKEND_DEVICE, &other) == KA_OK);
    CHECK(ka_output_open(other, 2, 44100, CARD, 1, &rate) == KA_ERROR_DEVICE_IN_USE);
    CHECK(ka_list_devices(KA_BACKEND_DEVICE, 1, &device, 1) == 1);
    ka_output_destroy(other);
    destroy(out);
}

static void test_the_same_device_goes_on_in_shared_mode(void)
{
    ka_output* out = create(1);
    uint32_t rate = 0;
    CHECK(ka_output_open(out, 2, 44100, CARD, 1, &rate) == KA_OK);
    ka_output_play_deck(out, 1);
    fake_alsa()->opens = EBUSY;
    CHECK(ka_output_reopen(out, 48000, CARD, 1, &rate) == KA_ERROR_DEVICE_IN_USE);
    int opened = fake_alsa()->opened;
    CHECK(ka_output_reopen(out, 0, CARD, 0, &rate) == KA_OK);
    CHECK(rate == 48000 && strcmp(fake_pulse()->opened, SINK) == 0);
    CHECK(ka_output_playing_deck(out) == 1);

    /* No output of the server is known to be it. The host then chooses, and the sound can still go on. */
    fake_pulse()->sinks[0].card = "1";
    CHECK(ka_output_reopen(out, 0, CARD, 0, &rate) == KA_ERROR_NOT_SHARED);
    fake_pulse()->sinks[0].card = NULL;
    CHECK(ka_output_reopen(out, 0, CARD, 0, &rate) == KA_ERROR_NOT_SHARED);
    CHECK(ka_output_reopen(out, 0, NULL, 0, &rate) == KA_OK);
    CHECK(strcmp(fake_pulse()->opened, "(default)") == 0 && ka_output_playing_deck(out) == 1);
    CHECK(fake_alsa()->opened == opened); /* no card is opened for it */
    destroy(out);

    /* Without a server the card is shared by ALSA, unless another program has it for itself: nobody waits for that. */
    out = create(0);
    fake_alsa()->opens = EBUSY;
    CHECK(ka_output_open(out, 2, 44100, CARD, 1, &rate) == KA_ERROR_DEVICE_IN_USE);
    CHECK(ka_output_open(out, 2, 0, CARD, 0, &rate) == KA_ERROR_NO_DEVICE);
    CHECK(ka_output_open(out, 2, 0, ":0,0", 0, &rate) == KA_ERROR_NO_DEVICE);
    CHECK(strcmp(fake_alsa()->name, "hw:0,0") == 0 && !fake_alsa()->waited);
    fake_alsa()->opens = 0;
    fake_alsa()->setsUp = EINVAL;
    CHECK(ka_output_open(out, 2, 44100, CARD, 1, &rate) == KA_ERROR_EXCLUSIVE_REFUSED);
    CHECK(ka_output_open(out, 2, 0, CARD, 0, &rate) == KA_OK);
    CHECK(rate == 48000 && strcmp(fake_alsa()->name, "dmix:0,0") == 0);
    CHECK(fake_alsa()->format == FAKE_FLOAT);

    /* One that ALSA can't share is opened itself, and asked once more to describe it. That doesn't wait either, and the sound plays. */
    static float frames[2 * 4800];
    fake_alsa()->setsUp = 0;
    fake_alsa()->hasNoMixer = 1;
    CHECK(ka_output_open(out, 2, 0, CARD, 0, &rate) == KA_OK);
    CHECK(rate == 48000 && strcmp(fake_alsa()->name, "hw:0,0") == 0);
    CHECK(ka_output_write(out, 0, frames, 4800) == 4800);
    CHECK(ka_output_start(out) == KA_OK);
    for (int ms = 0; ms < 5000 && fake_alsa()->writtenFrames < 4800; ms++) sleep_ms(1);
    CHECK(fake_alsa()->writtenFrames >= 4800);
    destroy(out);
}

/* The names that are tried for the default device end in the first card itself. */
static void test_the_default_device_never_waits_for_a_card_that_another_program_has(void)
{
    static float frames[2 * 4800];
    static const char* const ids[] = { NULL, "default" }; /* not chosen, and chosen from the list */
    for (int i = 0; i < 2; i++) {
        ka_output* out = create(0);
        uint32_t rate = 0;
        fake_alsa()->hasNoMixer = 1;
        fake_alsa()->opens = EBUSY;
        time_t before = time(NULL);
        CHECK(ka_output_open(out, 2, 0, ids[i], 0, &rate) == KA_ERROR_NO_DEVICE);
        CHECK(time(NULL) - before < 3 && !fake_alsa()->waited);
        CHECK(fake_alsa()->open == 0);

        /* Once the card is free it plays, and its writes wait for room as ever. */
        fake_alsa()->opens = 0;
        CHECK(ka_output_open(out, 2, 0, ids[i], 0, &rate) == KA_OK);
        CHECK(rate == 48000);
        CHECK(ka_output_write(out, 0, frames, 4800) == 4800);
        CHECK(ka_output_start(out) == KA_OK);
        for (int ms = 0; ms < 5000 && fake_alsa()->writtenFrames < 4800; ms++) sleep_ms(1);
        CHECK(fake_alsa()->writtenFrames >= 4800);
        destroy(out);
    }
}

/* A stop drops what the card has not played, so the end of the sound has to be before that. The card plays period by period here, each once the
 * output has made all that it can, so what it has played when the output says that it is silent is known. */
static void plays_the_end_of_the_sound(int isExclusive, uint32_t frameCount, int periodsBefore)
{
    static float frames[2 * 24000];
    for (int i = 0; i < 2 * 24000; i++) frames[i] = 0.5f;
    ka_output* out = create(isExclusive);
    uint32_t rate = 0;
    fake_alsa()->playsUpTo = 0;
    CHECK(ka_output_open(out, 2, 48000, isExclusive ? CARD : NULL, isExclusive, &rate) == KA_OK);
    CHECK(ka_output_write(out, 0, frames, frameCount) == frameCount);
    ka_output_end_of_stream(out, 0, 1);
    CHECK(ka_output_start(out) == KA_OK);

    uint32_t buffer = fake_alsa()->bufferFrames, period = buffer / fake_alsa()->openPeriods, heard = 0;
    for (int periods = 0; periods < periodsBefore + 20 && !ka_output_is_silenced(out); periods++) {
        fake_alsa()->playsUpTo = heard = (uint32_t)periods * period;
        for (int ms = 0; ms < 5000 && fake_alsa()->writtenFrames < heard + buffer; ms++) sleep_ms(1);
        CHECK(fake_alsa()->writtenFrames == heard + buffer);
        sleep_ms(3); /* it makes the period after that, which has no room yet */
        if (periods == periodsBefore) {
            ka_output_silence(out);
            CHECK(!ka_output_is_silenced(out));
        }
    }
    CHECK(ka_output_is_silenced(out));
    CHECK(heard > 0 && sample((int)(2 * heard) - 1) == 0);
    CHECK(sample(2 * (int)((uint32_t)periodsBefore * period)) != 0 || frameCount < (uint32_t)periodsBefore * period);
    CHECK(ka_output_stop(out) == KA_OK);
    CHECK(fake_alsa()->drops == 1);
    destroy(out);
}

static void test_a_card_plays_the_end_of_the_sound_before_it_stops(void)
{
    for (int isExclusive = 0; isExclusive < 2; isExclusive++) {
        for (int periods = 1; periods < 6; periods++) plays_the_end_of_the_sound(isExclusive, 24000, periods); /* a pause */
        plays_the_end_of_the_sound(isExclusive, 1000, 1); /* the end of the last file */
    }
}

static void test_of_several_outputs_of_one_device_the_default_one_is_shared(void)
{
    static const fake_pulse_sink sinks[] = { { "line_1", "Line 1", "0", "0" }, { "line_2", "Line 2", "0", "0" }, { "other", "Other", "1", "0" } };
    static const fake_alsa_card first = { 0, "First", "First Card", { { 0, "Out", 1 } }, 1 };
    ka_device devices[4];
    uint32_t rate = 0;
    ka_output* out = create(1);
    fake_alsa()->cards[1] = fake_alsa()->cards[0];
    fake_alsa()->cards[1].number = 1;
    fake_alsa()->cards[0] = first;
    fake_alsa()->cardCount = 2;
    memcpy(fake_pulse()->sinks, sinks, sizeof sinks);
    fake_pulse()->sinkCount = 3;
    fake_pulse()->sinks[0].card = fake_pulse()->sinks[1].card = "1";
    fake_pulse()->sinks[2].card = "0";

    CHECK(ka_list_devices(KA_BACKEND_DEVICE, 0, devices, 4) == 3);
    CHECK(strcmp(devices[0].cardId, CARD) == 0 && strcmp(devices[1].cardId, CARD) == 0 && strcmp(devices[2].cardId, "hw:CARD=First,DEV=0") == 0);
    for (int i = 0; i < 2; i++) {
        fake_pulse()->defaultSink = i;
        CHECK(ka_list_devices(KA_BACKEND_DEVICE, 1, devices, 4) == 2);
        CHECK(!devices[0].isDefault && devices[1].isDefault && strcmp(devices[1].id, CARD) == 0);
        CHECK(ka_output_open(out, 2, 44100, sinks[1].name, 1, &rate) == KA_OK);
        CHECK(strcmp(fake_alsa()->name, CARD) == 0);
        CHECK(ka_output_open(out, 2, 0, CARD, 0, &rate) == KA_OK);
        CHECK(strcmp(fake_pulse()->opened, sinks[i].name) == 0);
    }
    fake_pulse()->defaultSink = 2;
    CHECK(ka_output_open(out, 2, 0, CARD, 0, &rate) == KA_OK);
    CHECK(strcmp(fake_pulse()->opened, sinks[0].name) == 0);
    destroy(out);
}

static void test_a_card_with_two_periods_starts_at_every_rate(void)
{
    static const unsigned int rates[] = { 44100, 48000, 96000, 192000 };
    static float frames[2 * 24000];
    for (int periods = 2; periods <= 4; periods++) {
        for (int i = 0; i < 4; i++) {
            ka_output* out = create(1);
            uint32_t rate = 0;
            memcpy(fake_alsa()->rates, rates, sizeof rates);
            fake_alsa()->periods = (unsigned int)periods;
            CHECK(ka_output_open(out, 2, rates[i], CARD, 1, &rate) == KA_OK && rate == rates[i]);
            CHECK(ka_output_write(out, 0, frames, 24000) == 24000);
            CHECK(ka_output_start(out) == KA_OK);
            for (int ms = 0; ms < 2000 && ka_output_frames_consumed(out) < 24000; ms++) sleep_ms(1);
            CHECK(ka_output_frames_consumed(out) == 24000);
            CHECK(fake_alsa()->heardFrames > 0 && !fake_alsa()->startedEmpty);
            if (periods > 2) CHECK(fake_alsa()->startsAt == 2 * (fake_alsa()->bufferFrames / fake_alsa()->openPeriods));
            destroy(out);
        }
    }
}

static void test_a_device_of_shared_mode_is_opened_exclusively_on_its_card(void)
{
    ka_output* out = create(1);
    uint32_t rate = 0;
    CHECK(ka_output_open(out, 2, 44100, SINK, 1, &rate) == KA_OK);
    CHECK(rate == 44100 && strcmp(fake_alsa()->name, CARD) == 0);
    fake_pulse()->sinks[0].card = fake_pulse()->sinks[0].device = NULL;
    CHECK(ka_output_open(out, 2, 44100, SINK, 1, &rate) == KA_ERROR_EXCLUSIVE_REFUSED); /* as a headset without a cable */
    destroy(out);
}

static void test_shared_mode_beside_a_server_never_comes_near_a_card(void)
{
    ka_output* out = create(1);
    uint32_t rate = 0;
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
    CHECK(strcmp(fake_pulse()->opened, "(default)") == 0);
    CHECK(ka_output_reopen(out, 0, SINK, 0, &rate) == KA_OK);
    CHECK(strcmp(fake_pulse()->opened, SINK) == 0);
    CHECK(ka_output_device(out)->playback.format == ma_format_f32 && ka_output_device(out)->playback.channels == 2);
    CHECK(fake_alsa()->opened == 0 && fake_alsa()->asked == 0);
    destroy(out);

    /* Without one, it is opened as miniaudio does: started before it has anything to play. */
    static float frames[2 * 4800];
    out = create(0);
    CHECK(ka_output_open(out, 2, 0, NULL, 0, &rate) == KA_OK);
    CHECK(strcmp(fake_alsa()->name, "default") == 0);
    CHECK(ka_output_write(out, 0, frames, 4800) == 4800);
    CHECK(ka_output_start(out) == KA_OK);
    for (int ms = 0; ms < 5000 && ka_output_frames_consumed(out) < 4800; ms++) sleep_ms(1);
    CHECK(ka_output_frames_consumed(out) == 4800);
    CHECK(fake_alsa()->startedEmpty);
    destroy(out);
}

/* ---------------------------------------------------------------- a lost card */

static void test_a_card_that_was_unplugged_holds_nobody_up(void)
{
    static float frames[2 * 4800];
    ka_output* out = create(1);
    uint32_t rate = 0;
    CHECK(ka_output_open(out, 2, 44100, CARD, 1, &rate) == KA_OK);
    CHECK(ka_output_write(out, 0, frames, 4800) == 4800);
    CHECK(ka_output_start(out) == KA_OK);
    for (int ms = 0; ms < 5000 && ka_output_frames_consumed(out) == 0; ms++) sleep_ms(1);
    fake_alsa()->isLost = 1;
    fake_alsa()->cardCount = 0;
    sleep_ms(50); /* a write under way may still have been taken */
    int64_t ticks = ka_output_ticks(out);
    sleep_ms(50);
    CHECK(ka_output_ticks(out) == ticks); /* which is how the host notices */
    time_t before = time(NULL);
    CHECK(ka_output_reopen(out, 44100, CARD, 1, &rate) == KA_ERROR_NO_DEVICE);
    CHECK(time(NULL) - before < 3);
    CHECK(ka_output_reopen(out, 0, NULL, 0, &rate) == KA_OK);
    CHECK(strcmp(fake_pulse()->opened, "(default)") == 0);
    destroy(out);
}

int main(void)
{
    test_the_devices_of_the_cards_that_play_are_listed_by_name_without_opening_one();
    test_a_card_gets_every_sample_unchanged_from_the_first_one_on();
    test_a_card_plays_the_end_of_the_sound_before_it_stops();
    test_a_card_without_the_rate_runs_at_another_and_miniaudio_converts_nothing();
    test_a_card_that_is_not_had_exclusively_says_why_at_once();
    test_the_same_device_goes_on_in_shared_mode();
    test_the_default_device_never_waits_for_a_card_that_another_program_has();
    test_of_several_outputs_of_one_device_the_default_one_is_shared();
    test_a_card_with_two_periods_starts_at_every_rate();
    test_a_device_of_shared_mode_is_opened_exclusively_on_its_card();
    test_shared_mode_beside_a_server_never_comes_near_a_card();
    test_a_card_that_was_unplugged_holds_nobody_up();
    if (g_failures) fprintf(stderr, "%d check(s) failed\n", g_failures);
    else printf("all ALSA tests passed\n");
    return g_failures ? 1 : 0;
}

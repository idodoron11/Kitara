#include "fake_alsa.h"

#include <errno.h>
#include <poll.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/eventfd.h>
#include <time.h>
#include <unistd.h>

static fake_alsa_state g_fake;

fake_alsa_state* fake_alsa(void) { return &g_fake; }

void fake_alsa_reset(void)
{
    static const fake_alsa_card card = { 0, "PCH", "HDA Intel PCH", { { 0, "ALC897 Analog", 1 } }, 1 };
    memset(&g_fake, 0, sizeof g_fake);
    g_fake.cards[0] = card;
    g_fake.cardCount = 1;
    g_fake.formats = 1ull << FAKE_S16 | 1ull << FAKE_S24_3 | 1ull << FAKE_S24 | 1ull << FAKE_S32;
    g_fake.channels = 1u << 2;
    g_fake.rates[0] = 44100;
    g_fake.rates[1] = 48000;
    g_fake.wantedFrames = UINT32_MAX;
    g_fake.playsUpTo = UINT32_MAX;
}

static const fake_alsa_card* find_card(const char* name)
{
    char* end;
    long number = strtol(name, &end, 10);
    for (int i = 0; i < g_fake.cardCount; i++)
        if (strcmp(g_fake.cards[i].id, name) == 0 || (*end == 0 && g_fake.cards[i].number == number)) return &g_fake.cards[i];
    return NULL;
}

/* ---------------------------------------------------------------- the cards */

typedef struct { const fake_alsa_card* card; } snd_ctl_t;
typedef struct { const fake_alsa_card* card; } snd_ctl_card_info_t;
typedef struct { int device, stream; const char* name; } snd_pcm_info_t;

int snd_card_next(int* card)
{
    int next = -1;
    for (int i = 0; i < g_fake.cardCount; i++)
        if (g_fake.cards[i].number > *card && (next < 0 || g_fake.cards[i].number < next)) next = g_fake.cards[i].number;
    *card = next;
    return 0;
}

int snd_card_get_index(const char* name)
{
    const fake_alsa_card* card = find_card(name);
    return card ? card->number : -ENODEV;
}

int snd_ctl_open(snd_ctl_t** ctl, const char* name, int mode)
{
    const fake_alsa_card* card = find_card(name + 3);
    (void)mode;
    g_fake.asked++;
    if (!card) return -ENODEV;
    *ctl = malloc(sizeof **ctl);
    (*ctl)->card = card;
    return 0;
}

int snd_ctl_close(snd_ctl_t* ctl) { free(ctl); return 0; }
int snd_ctl_card_info_malloc(snd_ctl_card_info_t** info) { *info = calloc(1, sizeof **info); return 0; }
void snd_ctl_card_info_free(snd_ctl_card_info_t* info) { free(info); }
int snd_ctl_card_info(snd_ctl_t* ctl, snd_ctl_card_info_t* info) { info->card = ctl->card; return 0; }
const char* snd_ctl_card_info_get_id(const snd_ctl_card_info_t* info) { return info->card->id; }
const char* snd_ctl_card_info_get_name(const snd_ctl_card_info_t* info) { return info->card->name; }

int snd_ctl_pcm_next_device(snd_ctl_t* ctl, int* device)
{
    int after = *device;
    *device = -1;
    for (int i = ctl->card->deviceCount - 1; i >= 0; i--)
        if (ctl->card->devices[i].device > after) *device = ctl->card->devices[i].device;
    return 0;
}

size_t snd_pcm_info_sizeof(void) { return sizeof(snd_pcm_info_t); }
int snd_pcm_info_malloc(snd_pcm_info_t** info) { *info = calloc(1, sizeof **info); return 0; }
void snd_pcm_info_free(snd_pcm_info_t* info) { free(info); }
void snd_pcm_info_set_device(snd_pcm_info_t* info, unsigned int device) { info->device = (int)device; }
void snd_pcm_info_set_subdevice(snd_pcm_info_t* info, unsigned int subdevice) { (void)info; (void)subdevice; }
void snd_pcm_info_set_stream(snd_pcm_info_t* info, int stream) { info->stream = stream; }
const char* snd_pcm_info_get_name(const snd_pcm_info_t* info) { return info->name; }

int snd_ctl_pcm_info(snd_ctl_t* ctl, snd_pcm_info_t* info)
{
    for (int i = 0; i < ctl->card->deviceCount; i++) {
        const fake_alsa_device* device = &ctl->card->devices[i];
        if (device->device != info->device || device->plays != (info->stream == 0)) continue;
        info->name = device->name;
        return 0;
    }
    return -ENOENT;
}

/* ---------------------------------------------------------------- the names of the PCMs */

typedef struct { char name[64], description[128]; int plays; } hint;

int snd_device_name_hint(int card, const char* iface, void*** hints)
{
    void** found = calloc(4 * 4 + 2, sizeof *found);
    int count = 0;
    hint* first = calloc(1, sizeof *first);
    (void)card; (void)iface;
    strcpy(first->name, "default");
    strcpy(first->description, "Default Audio Device");
    first->plays = 1;
    found[count++] = first;
    for (int c = 0; c < g_fake.cardCount; c++) {
        for (int d = 0; d < g_fake.cards[c].deviceCount; d++) {
            const fake_alsa_device* device = &g_fake.cards[c].devices[d];
            hint* next = calloc(1, sizeof *next);
            snprintf(next->name, sizeof next->name, "hw:CARD=%s,DEV=%d", g_fake.cards[c].id, device->device);
            snprintf(next->description, sizeof next->description, "%s, %s\nDirect hardware device without any conversions", g_fake.cards[c].name, device->name);
            next->plays = device->plays;
            found[count++] = next;
        }
    }
    *hints = found;
    return 0;
}

static char* copy(const char* text) { char* to = malloc(strlen(text) + 1); return to ? strcpy(to, text) : NULL; }

char* snd_device_name_get_hint(const void* of, const char* id)
{
    const hint* h = of;
    if (strcmp(id, "NAME") == 0) return copy(h->name);
    if (strcmp(id, "DESC") == 0) return copy(h->description);
    return copy(h->plays ? "Output" : "Input");
}

int snd_device_name_free_hint(void** hints)
{
    for (int i = 0; hints[i]; i++) free(hints[i]);
    free(hints);
    return 0;
}

int snd_config_update_free_global(void) { return 0; }

/* ---------------------------------------------------------------- a PCM */

typedef struct { uint64_t formats; uint32_t channels; unsigned int rates[4], periods; unsigned long bufferFrames; } snd_pcm_hw_params_t;
typedef struct { unsigned long startsAt, leastRoom; } snd_pcm_sw_params_t;
typedef struct { unsigned int channels; unsigned int pos[32]; } snd_pcm_chmap_t;
typedef struct { int isHardware, mode, ready, isRunning; } snd_pcm_t; /* ready: a descriptor that is readable while it takes frames */

static int find_device(const char* name)
{
    char card[64];
    int device = 0;
    if (sscanf(name, "hw:CARD=%63[^,],DEV=%d", card, &device) < 1 && sscanf(strchr(name, ':') ? strchr(name, ':') : "", ":%63[^,],%d", card, &device) < 1) return -ENOENT;
    const fake_alsa_card* found = find_card(card);
    if (!found) return -ENODEV;
    for (int i = 0; i < found->deviceCount; i++)
        if (found->devices[i].device == device && found->devices[i].plays) return 0;
    return -ENOENT;
}

int snd_pcm_open(snd_pcm_t** pcm, const char* name, int stream, int mode)
{
    int isHardware = strncmp(name, "hw:", 3) == 0;
    int isCard = isHardware || (strcmp(name, "default") == 0 && g_fake.hasNoMixer); /* else it is shared: a dmix, or a plug-in of a sound server */
    (void)stream;
    g_fake.opened++;
    snprintf(g_fake.name, sizeof g_fake.name, "%s", name);
    int error = strcmp(name, "default") == 0 ? 0 : find_device(name);
    if (error) return error;
    if (strncmp(name, "dmix:", 5) == 0 && (g_fake.hasNoMixer || g_fake.opens == EBUSY)) return g_fake.hasNoMixer ? -ENOENT : -EBUSY; /* it never waits */
    if (isCard && (g_fake.opens == EBUSY || g_fake.open) && !(mode & 1)) g_fake.waited = 1;
    if (isCard && g_fake.open) return -EBUSY;
    if (isCard && g_fake.opens) return -g_fake.opens;
    *pcm = calloc(1, sizeof **pcm);
    (*pcm)->isHardware = isHardware;
    (*pcm)->mode = mode;
    (*pcm)->ready = eventfd(1, 0);
    g_fake.open++;
    g_fake.writtenFrames = 0;
    g_fake.heardFrames = 0;
    g_fake.startedEmpty = g_fake.drops = 0;
    return 0;
}

int snd_pcm_close(snd_pcm_t* pcm)
{
    close(pcm->ready);
    free(pcm);
    g_fake.open--;
    return 0;
}

int snd_pcm_nonblock(snd_pcm_t* pcm, int nonblock) { pcm->mode = nonblock ? pcm->mode | 1 : pcm->mode & ~1; return 0; }

size_t snd_pcm_hw_params_sizeof(void) { return sizeof(snd_pcm_hw_params_t); }

int snd_pcm_hw_params_any(snd_pcm_t* pcm, snd_pcm_hw_params_t* params)
{
    static const unsigned int shared[4] = { 48000 };
    params->formats = pcm->isHardware ? g_fake.formats : ~0ull;
    params->channels = pcm->isHardware ? g_fake.channels : 1u << 2;
    memcpy(params->rates, pcm->isHardware ? g_fake.rates : shared, sizeof params->rates);
    return 0;
}

int snd_pcm_hw_params_set_access(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, int access) { (void)pcm; (void)params; (void)access; return 0; }
int snd_pcm_hw_params_test_format(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, int format) { (void)pcm; return params->formats >> format & 1 ? 0 : -EINVAL; }

int snd_pcm_hw_params_set_format(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, int format)
{
    (void)pcm;
    if (!(params->formats >> format & 1)) return -EINVAL;
    params->formats = 1ull << format;
    for (int i = 0; i < 4; i++)
        if (g_fake.rateOnlyIn16 != 0 && format != FAKE_S16 && params->rates[i] == g_fake.rateOnlyIn16) params->rates[i] = 0;
    return 0;
}

int snd_pcm_hw_params_set_channels_minmax(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, unsigned int* least, unsigned int* most)
{
    uint32_t left = 0;
    (void)pcm;
    for (unsigned int n = *least; n <= *most && n < 32; n++) left |= params->channels & 1u << n;
    if (!left) return -EINVAL;
    params->channels = left;
    return 0;
}

int snd_pcm_hw_params_set_channels(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, unsigned int channels) { return snd_pcm_hw_params_set_channels_minmax(pcm, params, &channels, &channels); }

int snd_pcm_hw_params_get_channels_min(const snd_pcm_hw_params_t* params, unsigned int* channels)
{
    for (*channels = 1; *channels < 32 && !(params->channels >> *channels & 1); ++*channels) { }
    return 0;
}

int snd_pcm_hw_params_get_channels_max(const snd_pcm_hw_params_t* params, unsigned int* channels)
{
    for (*channels = 31; *channels > 0 && !(params->channels >> *channels & 1); --*channels) { }
    return 0;
}

int snd_pcm_hw_params_test_channels(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, unsigned int channels) { (void)pcm; return channels < 32 && params->channels >> channels & 1 ? 0 : -EINVAL; }

int snd_pcm_hw_params_set_channels_near(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, unsigned int* channels)
{
    unsigned int nearest = 0;
    for (unsigned int n = 1; n < 32; n++)
        if ((params->channels >> n & 1) && (nearest == 0 || abs((int)n - (int)*channels) < abs((int)nearest - (int)*channels))) nearest = n;
    *channels = nearest;
    return snd_pcm_hw_params_set_channels(pcm, params, nearest);
}

int snd_pcm_hw_params_set_rate_resample(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, unsigned int resample) { (void)pcm; (void)params; (void)resample; return 0; }

int snd_pcm_hw_params_set_rate(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, unsigned int rate, int direction)
{
    int isThere = 0;
    (void)pcm; (void)direction;
    for (int i = 0; i < 4; i++) isThere |= rate != 0 && params->rates[i] == rate;
    if (!isThere) return -EINVAL;
    memset(params->rates, 0, sizeof params->rates);
    params->rates[0] = rate;
    return 0;
}

int snd_pcm_hw_params_set_rate_near(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, unsigned int* rate, int* direction)
{
    unsigned int nearest = 0;
    (void)direction;
    for (int i = 0; i < 4; i++)
        if (params->rates[i] != 0 && (nearest == 0 || abs((int)params->rates[i] - (int)*rate) < abs((int)nearest - (int)*rate))) nearest = params->rates[i];
    *rate = nearest;
    return snd_pcm_hw_params_set_rate(pcm, params, nearest, 0);
}

int snd_pcm_hw_params_test_rate(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, unsigned int rate, int direction)
{
    snd_pcm_hw_params_t copied = *params;
    return snd_pcm_hw_params_set_rate(pcm, &copied, rate, direction);
}

static int rate_beyond(const snd_pcm_hw_params_t* params, unsigned int* rate, int isMost)
{
    *rate = 0;
    for (int i = 0; i < 4; i++)
        if (params->rates[i] != 0 && (*rate == 0 || (params->rates[i] > *rate) == isMost)) *rate = params->rates[i];
    return 0;
}

int snd_pcm_hw_params_get_rate_min(const snd_pcm_hw_params_t* params, unsigned int* rate, int* direction) { (void)direction; return rate_beyond(params, rate, 0); }
int snd_pcm_hw_params_get_rate_max(const snd_pcm_hw_params_t* params, unsigned int* rate, int* direction) { (void)direction; return rate_beyond(params, rate, 1); }

int snd_pcm_hw_params_set_periods_near(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, unsigned int* periods, int* direction)
{
    (void)direction;
    if (pcm->isHardware && g_fake.periods != 0) *periods = g_fake.periods;
    params->periods = *periods;
    return 0;
}

int snd_pcm_hw_params_set_buffer_size_near(snd_pcm_t* pcm, snd_pcm_hw_params_t* params, unsigned long* frames) { (void)pcm; params->bufferFrames = *frames; return 0; }

int snd_pcm_hw_params(snd_pcm_t* pcm, snd_pcm_hw_params_t* params)
{
    if (pcm->isHardware && g_fake.setsUp) return -g_fake.setsUp;
    for (g_fake.format = 0; !(params->formats >> g_fake.format & 1); g_fake.format++) { }
    snd_pcm_hw_params_get_channels_min(params, &g_fake.openChannels);
    g_fake.rate = params->rates[0];
    g_fake.bufferFrames = (uint32_t)params->bufferFrames;
    g_fake.openPeriods = params->periods;
    return 0;
}

size_t snd_pcm_sw_params_sizeof(void) { return sizeof(snd_pcm_sw_params_t); }
int snd_pcm_sw_params_current(snd_pcm_t* pcm, snd_pcm_sw_params_t* params) { (void)pcm; params->startsAt = 1; return 0; }
int snd_pcm_sw_params_get_boundary(const snd_pcm_sw_params_t* params, unsigned long* frames) { (void)params; *frames = 1ul << 30; return 0; }
int snd_pcm_sw_params_set_avail_min(snd_pcm_t* pcm, snd_pcm_sw_params_t* params, unsigned long frames) { (void)pcm; params->leastRoom = frames; return 0; }
int snd_pcm_sw_params_set_start_threshold(snd_pcm_t* pcm, snd_pcm_sw_params_t* params, unsigned long frames) { (void)pcm; params->startsAt = frames; return 0; }
int snd_pcm_sw_params_set_stop_threshold(snd_pcm_t* pcm, snd_pcm_sw_params_t* params, unsigned long frames) { (void)pcm; (void)params; (void)frames; return 0; }
int snd_pcm_sw_params(snd_pcm_t* pcm, snd_pcm_sw_params_t* params) { (void)pcm; g_fake.startsAt = (uint32_t)params->startsAt; g_fake.leastRoom = (uint32_t)params->leastRoom; return 0; }

snd_pcm_chmap_t* snd_pcm_get_chmap(snd_pcm_t* pcm)
{
    if (!pcm->isHardware || !g_fake.map) return NULL;
    snd_pcm_chmap_t* map = calloc(1, sizeof *map);
    map->channels = g_fake.openChannels;
    memcpy(map->pos, g_fake.map, map->channels * sizeof map->pos[0]);
    return map;
}

int snd_pcm_state(snd_pcm_t* pcm) { return pcm->isRunning ? 3 : 2; }
int snd_pcm_prepare(snd_pcm_t* pcm) { (void)pcm; return 0; }

int snd_pcm_start(snd_pcm_t* pcm)
{
    if (g_fake.writtenFrames == g_fake.heardFrames) g_fake.startedEmpty = 1;
    pcm->isRunning = 1;
    return 0;
}

int snd_pcm_drop(snd_pcm_t* pcm)
{
    pcm->isRunning = 0;
    g_fake.drops++;
    return 0;
}

int snd_pcm_recover(snd_pcm_t* pcm, int error, int silent) { (void)pcm; (void)silent; return error; }

static size_t frame_size(void) { return g_fake.openChannels * (g_fake.format == FAKE_S16 ? 2 : g_fake.format == FAKE_S24_3 ? 3 : 4); }

long snd_pcm_writei(snd_pcm_t* pcm, const void* frames, unsigned long count)
{
    if (g_fake.isLost) return -ENODEV;
    if (pcm->mode & 1) g_fake.isWrittenWithoutWaiting = 1;
    uint32_t at = g_fake.writtenFrames;
    if ((at + count) * frame_size() <= sizeof g_fake.written) memcpy(g_fake.written + at * frame_size(), frames, count * frame_size());
    g_fake.writtenFrames = at + (uint32_t)count;
    if (!pcm->isRunning && g_fake.writtenFrames - g_fake.heardFrames >= g_fake.startsAt) snd_pcm_start(pcm);
    return (long)count;
}

int snd_pcm_poll_descriptors_count(snd_pcm_t* pcm) { (void)pcm; return 1; }

int snd_pcm_poll_descriptors(snd_pcm_t* pcm, struct pollfd* descriptors, unsigned int space)
{
    if (space < 1) return 0;
    descriptors->fd = pcm->ready;
    descriptors->events = POLLIN;
    descriptors->revents = 0;
    return 1;
}

/* Time passes here: whenever it is asked for room and has none, it plays a period of its buffer, if it runs. */
int snd_pcm_poll_descriptors_revents(snd_pcm_t* pcm, struct pollfd* descriptors, unsigned int count, unsigned short* events)
{
    (void)descriptors; (void)count;
    *events = 0;
    uint32_t queued = g_fake.writtenFrames - g_fake.heardFrames, period = g_fake.bufferFrames / g_fake.openPeriods;
    int isStuck = !pcm->isRunning && queued < g_fake.startsAt && g_fake.bufferFrames - queued < g_fake.leastRoom; /* it plays nothing that would make room */
    if (!g_fake.isLost && (isStuck || g_fake.writtenFrames >= g_fake.wantedFrames)) {
        uint64_t taken;
        if (read(pcm->ready, &taken, sizeof taken) < 0) return -errno; /* no longer readable: whoever waits for it now waits */
        return 0;
    }
    if (pcm->isRunning && queued + period > g_fake.bufferFrames) {
        if (g_fake.playsUpTo - g_fake.heardFrames < period) { /* no time has passed: it has no room, and is asked again */
            struct timespec moment = { 0, 1000000 };
            nanosleep(&moment, NULL);
            return 0;
        }
        g_fake.heardFrames += period;
    }
    *events = POLLOUT;
    return 0;
}

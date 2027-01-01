#include "ka_cards.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#if defined(MA_SUPPORT_ALSA)

/* miniaudio has this for every system, but declares it only within its implementation. */
extern ma_proc ma_dlsym(ma_log* log, ma_handle library, const char* symbol);

/* Of ALSA's control interface, which miniaudio doesn't use. */
#define CTL_READONLY 4
#define STREAM_PLAYBACK 0
typedef struct snd_ctl snd_ctl;
typedef struct card_info card_info;
typedef struct pcm_info pcm_info;
typedef struct control {
    int (*card_next)(int* card);
    int (*ctl_open)(snd_ctl** ctl, const char* name, int mode);
    int (*ctl_close)(snd_ctl* ctl);
    int (*ctl_card_info)(snd_ctl* ctl, card_info* info);
    int (*ctl_pcm_next_device)(snd_ctl* ctl, int* device);
    int (*ctl_pcm_info)(snd_ctl* ctl, pcm_info* info);
    int (*card_info_malloc)(card_info** info);
    void (*card_info_free)(card_info* info);
    const char* (*card_info_get_id)(const card_info* info);
    const char* (*card_info_get_name)(const card_info* info);
    int (*pcm_info_malloc)(pcm_info** info);
    void (*pcm_info_free)(pcm_info* info);
    void (*pcm_info_set_device)(pcm_info* info, unsigned int device);
    void (*pcm_info_set_subdevice)(pcm_info* info, unsigned int subdevice);
    void (*pcm_info_set_stream)(pcm_info* info, int stream);
    const char* (*pcm_info_get_name)(const pcm_info* info);
} control;

/* Returns 0, or nonzero when the library lacks something. */
static int find_control(ma_context* alsa, control* c)
{
    int missing = 0;
#define FIND(member, name) missing |= !(*(ma_proc*)&c->member = ma_dlsym(ma_context_get_log(alsa), alsa->alsa.asoundSO, name))
    FIND(card_next, "snd_card_next");
    FIND(ctl_open, "snd_ctl_open");
    FIND(ctl_close, "snd_ctl_close");
    FIND(ctl_card_info, "snd_ctl_card_info");
    FIND(ctl_pcm_next_device, "snd_ctl_pcm_next_device");
    FIND(ctl_pcm_info, "snd_ctl_pcm_info");
    FIND(card_info_malloc, "snd_ctl_card_info_malloc");
    FIND(card_info_free, "snd_ctl_card_info_free");
    FIND(card_info_get_id, "snd_ctl_card_info_get_id");
    FIND(card_info_get_name, "snd_ctl_card_info_get_name");
    FIND(pcm_info_malloc, "snd_pcm_info_malloc");
    FIND(pcm_info_free, "snd_pcm_info_free");
    FIND(pcm_info_set_device, "snd_pcm_info_set_device");
    FIND(pcm_info_set_subdevice, "snd_pcm_info_set_subdevice");
    FIND(pcm_info_set_stream, "snd_pcm_info_set_stream");
    FIND(pcm_info_get_name, "snd_pcm_info_get_name");
#undef FIND
    return missing;
}

typedef struct card_list { ka_card_device* devices; int count; } card_list;

static void add(card_list* list, int card, int device, const char* cardId, const char* cardName, const char* name)
{
    ka_card_device* more = (ka_card_device*)realloc(list->devices, (size_t)(list->count + 1) * sizeof *more);
    if (!more) return;
    list->devices = more;
    ka_card_device* added = &more[list->count++];
    added->card = card;
    added->device = device;
    snprintf(added->id, sizeof added->id, "hw:CARD=%s,DEV=%d", cardId, device);
    snprintf(added->name, sizeof added->name, *name ? "%s, %s" : "%s", cardName, name);
}

/* A card that can't be asked, as it went just now or belongs to another user, has no devices. */
static void read_card(const control* c, int card, card_info* cardInfo, pcm_info* info, card_list* list)
{
    char name[32];
    snd_ctl* ctl;
    snprintf(name, sizeof name, "hw:%d", card);
    if (c->ctl_open(&ctl, name, CTL_READONLY) < 0) return;
    if (c->ctl_card_info(ctl, cardInfo) >= 0) {
        for (int device = -1; c->ctl_pcm_next_device(ctl, &device) >= 0 && device >= 0; ) {
            c->pcm_info_set_device(info, (unsigned int)device);
            c->pcm_info_set_subdevice(info, 0);
            c->pcm_info_set_stream(info, STREAM_PLAYBACK);
            if (c->ctl_pcm_info(ctl, info) < 0) continue; /* it only records */
            add(list, card, device, c->card_info_get_id(cardInfo), c->card_info_get_name(cardInfo), c->pcm_info_get_name(info));
        }
    }
    c->ctl_close(ctl);
}

int ka_cards_read(ma_context* alsa, ka_card_device** devices)
{
    control c;
    card_info* cardInfo = NULL;
    pcm_info* info = NULL;
    card_list list = { NULL, 0 };
    *devices = NULL;
    if (find_control(alsa, &c)) return 0;
    if (c.card_info_malloc(&cardInfo) >= 0) {
        if (c.pcm_info_malloc(&info) >= 0) {
            for (int card = -1; c.card_next(&card) >= 0 && card >= 0; ) read_card(&c, card, cardInfo, info, &list);
            c.pcm_info_free(info);
        }
        c.card_info_free(cardInfo);
    }
    *devices = list.devices;
    return list.count;
}

int ka_cards_wants_low_24(const ma_device* device)
{
    return device->pContext->backend == ma_backend_alsa && device->alsa.isLow24Playback;
}

#else

int ka_cards_read(ma_context* alsa, ka_card_device** devices)
{
    (void)alsa;
    *devices = NULL;
    return 0;
}

int ka_cards_wants_low_24(const ma_device* device) { (void)device; return 0; }

#endif

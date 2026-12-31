#include "ka_devices.h"
#include "ka_cards.h"
#include "ka_sinks.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#if defined(_WIN32)
#define COBJMACROS
#include <windows.h>
#include <mmdeviceapi.h>

/* As in mmdeviceapi.h, which gives them to C++ only; no import library has them. */
static const GUID enumeratorClass = { 0xBCDE0395, 0xE52F, 0x467C, { 0x8E, 0x3D, 0xC4, 0x57, 0x92, 0x91, 0x69, 0x2E } };
static const GUID enumeratorInterface = { 0xA95664D2, 0x9614, 0x4F35, { 0xA7, 0x46, 0xDE, 0x8D, 0xB6, 0x36, 0x17, 0xE6 } };
static const GUID clientInterface = { 0x7991EEC9, 0x7E89, 0x4D85, { 0x83, 0x90, 0x6C, 0x70, 0x3C, 0xEC, 0x60, 0xC0 } };
#endif

/* Returns 0, or nonzero for a backend whose ids have no text here: Kitara plays through none of those. */
static int write_id(ma_backend backend, const ma_device_id* id, char* text, size_t size)
{
    switch (backend) {
#if defined(_WIN32)
    case ma_backend_wasapi: return WideCharToMultiByte(CP_UTF8, 0, (const wchar_t*)id->wasapi, -1, text, (int)size, NULL, NULL) == 0;
#endif
    case ma_backend_coreaudio:  snprintf(text, size, "%s", id->coreaudio); return 0;
    case ma_backend_pulseaudio: snprintf(text, size, "%s", id->pulse); return 0;
    case ma_backend_alsa:       snprintf(text, size, "%s", id->alsa); return 0;
    case ma_backend_null:       snprintf(text, size, "%d", id->nullbackend); return 0;
    default: return 1;
    }
}

static int copy_id(char* to, size_t size, const char* text)
{
    int length = snprintf(to, size, "%s", text);
    return length < 0 || (size_t)length >= size;
}

int ka_devices_find_id(ma_backend backend, const char* text, ma_device_id* id)
{
    memset(id, 0, sizeof *id);
    switch (backend) {
#if defined(_WIN32)
    case ma_backend_wasapi:
        return MultiByteToWideChar(CP_UTF8, 0, text, -1, (wchar_t*)id->wasapi, sizeof id->wasapi / sizeof id->wasapi[0]) == 0;
#endif
    case ma_backend_coreaudio:  return copy_id(id->coreaudio, sizeof id->coreaudio, text);
    case ma_backend_pulseaudio: return copy_id(id->pulse, sizeof id->pulse, text);
    case ma_backend_alsa:       return copy_id(id->alsa, sizeof id->alsa, text);
    case ma_backend_null: {
        char* end;
        id->nullbackend = (int)strtol(text, &end, 10);
        return end == text || *end != 0;
    }
    default: return 1;
    }
}

int ka_devices_list(ma_context* context, ka_device* devices, int capacity)
{
    ma_device_info* infos;
    ma_uint32 infoCount;
    if (ma_context_get_devices(context, &infos, &infoCount, NULL, NULL) != MA_SUCCESS) return KA_ERROR_DEVICE_FAILED;
    int count = 0;
    for (ma_uint32 i = 0; i < infoCount; i++) {
        ka_device device;
        if (write_id(context->backend, &infos[i].id, device.id, sizeof device.id)) continue;
        snprintf(device.name, sizeof device.name, "%s", infos[i].name);
        device.cardId[0] = 0;
        device.isDefault = infos[i].isDefault != 0;
        if (count < capacity) devices[count] = device;
        count++;
    }
    return count;
}

/* ---------------------------------------------------------------- the same device in both modes */

#define CARD_PREFIX "hw:CARD="

/* An output of shared mode that is a device of a card. A server can have several for one device. */
typedef struct card_output { char id[256]; int card, device; } card_output;

/* What there is in exclusive mode and what of that in shared mode. */
typedef struct card_map {
    ka_card_device* cards;
    int cardCount;
    card_output* outputs;
    int outputCount;
    char defaultId[256]; /* of the system's default output; empty when nobody says */
} card_map;

static void add_output(void* user, const char* id, int card, int device)
{
    card_map* map = (card_map*)user;
    card_output* more = (card_output*)realloc(map->outputs, (size_t)(map->outputCount + 1) * sizeof *more);
    if (!more) return;
    map->outputs = more;
    snprintf(more[map->outputCount].id, sizeof more->id, "%s", id);
    more[map->outputCount].card = card;
    more[map->outputCount].device = device;
    map->outputCount++;
}

static void read_map(ma_context* shared, ma_context* cards, card_map* map)
{
    ma_device_info* infos;
    ma_uint32 infoCount = 0;
    memset(map, 0, sizeof *map);
    map->cardCount = ka_cards_read(cards, &map->cards);
    if (map->cardCount == 0) return;
    if (shared->backend == ma_backend_pulseaudio) {
        ka_sinks_read(shared, add_output, map);
    } else if (shared->backend == ma_backend_alsa) { /* miniaudio's own form: it finds the way to share the device */
        for (int i = 0; i < map->cardCount; i++) {
            char id[32];
            snprintf(id, sizeof id, ":%d,%d", map->cards[i].card, map->cards[i].device);
            add_output(map, id, map->cards[i].card, map->cards[i].device);
        }
    }
    if (ma_context_get_devices(shared, &infos, &infoCount, NULL, NULL) != MA_SUCCESS) return;
    for (ma_uint32 i = 0; i < infoCount; i++) if (infos[i].isDefault) write_id(shared->backend, &infos[i].id, map->defaultId, sizeof map->defaultId);
}

static void free_map(card_map* map)
{
    free(map->cards);
    free(map->outputs);
}

/* NULL for an output that is no card's. */
static const ka_card_device* card_of(const card_map* map, const char* outputId)
{
    for (int o = 0; o < map->outputCount; o++) {
        if (strcmp(map->outputs[o].id, outputId) != 0) continue;
        for (int i = 0; i < map->cardCount; i++)
            if (map->cards[i].card == map->outputs[o].card && map->cards[i].device == map->outputs[o].device) return &map->cards[i];
    }
    return NULL;
}

/* The default one if it is among several, else the first; NULL for none. */
static const char* output_of(const card_map* map, const ka_card_device* card)
{
    const char* first = NULL;
    for (int o = 0; o < map->outputCount; o++) {
        const card_output* output = &map->outputs[o];
        if (output->card != card->card || output->device != card->device) continue;
        if (strcmp(output->id, map->defaultId) == 0) return output->id;
        if (!first) first = output->id;
    }
    return first;
}

int ka_devices_is_card(const char* id) { return strncmp(id, CARD_PREFIX, sizeof CARD_PREFIX - 1) == 0; }

int ka_devices_list_cards(ma_context* shared, ma_context* cards, ka_device* devices, int capacity)
{
    card_map map;
    read_map(shared, cards, &map);
    const ka_card_device* inUse = card_of(&map, map.defaultId);
    int count = map.cardCount;
    for (int i = 0; i < count && i < capacity; i++) {
        snprintf(devices[i].id, sizeof devices[i].id, "%s", map.cards[i].id);
        snprintf(devices[i].name, sizeof devices[i].name, "%s", map.cards[i].name);
        snprintf(devices[i].cardId, sizeof devices[i].cardId, "%s", map.cards[i].id);
        devices[i].isDefault = inUse == &map.cards[i];
    }
    free_map(&map);
    return count;
}

void ka_devices_find_cards(ma_context* shared, ma_context* cards, ka_device* devices, int count)
{
    card_map map;
    read_map(shared, cards, &map);
    for (int i = 0; i < count; i++) {
        const ka_card_device* card = card_of(&map, devices[i].id);
        if (card) snprintf(devices[i].cardId, sizeof devices[i].cardId, "%s", card->id);
    }
    free_map(&map);
}

int ka_devices_find_shared(ma_context* shared, ma_context* cards, const char* cardId, char* id, size_t size)
{
    card_map map;
    const char* found = NULL;
    read_map(shared, cards, &map);
    for (int i = 0; i < map.cardCount && !found; i++)
        if (strcmp(map.cards[i].id, cardId) == 0) found = output_of(&map, &map.cards[i]);
    int isMissing = !found || copy_id(id, size, found);
    free_map(&map);
    return isMissing;
}

int ka_devices_find_card(ma_context* shared, ma_context* cards, const char* sharedId, char* id, size_t size)
{
    card_map map;
    read_map(shared, cards, &map);
    const ka_card_device* card = card_of(&map, sharedId);
    int isMissing = !card || copy_id(id, size, card->id);
    free_map(&map);
    return isMissing;
}

int ka_devices_get_default(ma_context* context, ma_device_info* info)
{
    memset(info, 0, sizeof *info);
    return ma_context_get_device_info(context, ma_device_type_playback, NULL, info) != MA_SUCCESS;
}

int ka_devices_has_default_moved(ma_backend backend, const ma_device_id* openedId, uint32_t openedRate, uint32_t internalRate, const ma_device_info* info)
{
    if (internalRate != openedRate) return 1; /* the stream itself was moved, on Core Audio */
    switch (backend) {
    case ma_backend_wasapi: /* without a default device it is to be reopened too, and then fails as it should */
        return !info || !ma_device_id_equal(&info->id, openedId);
    case ma_backend_pulseaudio: /* the server has moved the stream, and resamples it if the rates differ */
        return info && info->nativeDataFormatCount > 0 && info->nativeDataFormats[0].sampleRate != openedRate;
    default:
        return 0;
    }
}

uint32_t ka_devices_lost_on_close(ma_backend backend, int isExclusive, uint32_t periodFrames, uint32_t periods)
{
    /* The frames are counted when they are made. Whether they are in the device's buffer by then depends on the system. */
    switch (backend) {
    case ma_backend_wasapi:
        /* Exclusively two whole buffers take turns, and a stop waits for part of one at most. In shared mode a stop plays out what is in the buffer. The last piece
         * may still wait for room, and is in the buffer as soon as the device asks for more. */
        return isExclusive ? 2 * periodFrames * periods : 1;
    case ma_backend_pulseaudio: return periodFrames; /* miniaudio has the server hold one, whatever the number is, and makes frames only once there is room for them */
    case ma_backend_alsa:       return periodFrames * (periods + 1); /* the whole buffer, and the period made last, which still waits for room in it */
    case ma_backend_coreaudio:  return 2 * periodFrames; /* nobody documents that a stop waits for them: the ones made last, and those before them, which are playing */
    default:                    return 0; /* the null backend: nobody hears it */
    }
}

/* ---------------------------------------------------------------- the devices on Windows */

#if defined(_WIN32)

struct ka_device_watch {
    IMMNotificationClient client; /* first: COM's pointer to it is one to this */
    IMMDeviceEnumerator* enumerator;
    void (*default_changed)(void* user);
    void (*one_left)(void* user);
    void* user;
};

static HRESULT STDMETHODCALLTYPE client_query(IMMNotificationClient* self, REFIID iid, void** object)
{
    if (!IsEqualIID(iid, &IID_IUnknown) && !IsEqualIID(iid, &clientInterface)) {
        *object = NULL;
        return E_NOINTERFACE;
    }
    *object = self;
    return S_OK;
}

/* Nobody else owns it: it lives from start to stop, and Windows has let go of it by then. */
static ULONG STDMETHODCALLTYPE client_add_ref(IMMNotificationClient* self) { (void)self; return 1; }
static ULONG STDMETHODCALLTYPE client_release(IMMNotificationClient* self) { (void)self; return 1; }

static HRESULT STDMETHODCALLTYPE client_state_changed(IMMNotificationClient* self, LPCWSTR id, DWORD state)
{
    ka_device_watch* watch = (ka_device_watch*)self;
    (void)id;
    if (!(state & DEVICE_STATE_ACTIVE)) watch->one_left(watch->user);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE client_added(IMMNotificationClient* self, LPCWSTR id) { (void)self; (void)id; return S_OK; }
static HRESULT STDMETHODCALLTYPE client_removed(IMMNotificationClient* self, LPCWSTR id)
{
    ka_device_watch* watch = (ka_device_watch*)self;
    (void)id;
    watch->one_left(watch->user);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE client_default_changed(IMMNotificationClient* self, EDataFlow flow, ERole role, LPCWSTR id)
{
    ka_device_watch* watch = (ka_device_watch*)self;
    (void)id;
    if (flow == eRender && role == eConsole) watch->default_changed(watch->user); /* it comes once for each role; miniaudio opens this one */
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE client_property_changed(IMMNotificationClient* self, LPCWSTR id, const PROPERTYKEY key)
{
    (void)self; (void)id; (void)key;
    return S_OK;
}

static IMMNotificationClientVtbl g_client = {
    client_query, client_add_ref, client_release,
    client_state_changed, client_added, client_removed, client_default_changed, client_property_changed
};

ka_device_watch* ka_device_watch_start(ma_backend backend, void (*default_changed)(void* user), void (*one_left)(void* user), void* user)
{
    if (backend != ma_backend_wasapi) return NULL;
    ka_device_watch* watch = (ka_device_watch*)calloc(1, sizeof *watch);
    if (!watch) return NULL;
    watch->client.lpVtbl = &g_client;
    watch->default_changed = default_changed;
    watch->one_left = one_left;
    watch->user = user;
    /* COM is there on every thread of the process while miniaudio's context is, which keeps a multithreaded apartment. */
    if (FAILED(CoCreateInstance(&enumeratorClass, NULL, CLSCTX_ALL, &enumeratorInterface, (void**)&watch->enumerator))) {
        watch->enumerator = NULL;
        return watch;
    }
    if (FAILED(IMMDeviceEnumerator_RegisterEndpointNotificationCallback(watch->enumerator, &watch->client))) {
        IMMDeviceEnumerator_Release(watch->enumerator);
        watch->enumerator = NULL;
    }
    return watch;
}

void ka_device_watch_stop(ka_device_watch* watch)
{
    if (!watch) return;
    if (watch->enumerator) {
        IMMDeviceEnumerator_UnregisterEndpointNotificationCallback(watch->enumerator, &watch->client);
        IMMDeviceEnumerator_Release(watch->enumerator);
    }
    free(watch);
}

int ka_device_watch_is_gone(ka_device_watch* watch, const ma_device_id* id)
{
    IMMDevice* device;
    DWORD state;
    if (!watch || !watch->enumerator) return 0; /* nobody knows */
    if (FAILED(IMMDeviceEnumerator_GetDevice(watch->enumerator, (const wchar_t*)id->wasapi, &device))) return 1;
    int isGone = FAILED(IMMDevice_GetState(device, &state)) || !(state & DEVICE_STATE_ACTIVE);
    IMMDevice_Release(device);
    return isGone;
}

struct IMMDeviceEnumerator** ka_device_watch_enumerator(ka_device_watch* watch) { return &watch->enumerator; }

void ka_device_watch_wait(uint32_t milliseconds) { Sleep(milliseconds); }

#else

ka_device_watch* ka_device_watch_start(ma_backend backend, void (*default_changed)(void* user), void (*one_left)(void* user), void* user)
{
    (void)backend; (void)default_changed; (void)one_left; (void)user;
    return NULL;
}

int ka_device_watch_is_gone(ka_device_watch* watch, const ma_device_id* id)
{
    (void)watch; (void)id;
    return 0;
}

void ka_device_watch_wait(uint32_t milliseconds) { (void)milliseconds; }

void ka_device_watch_stop(ka_device_watch* watch) { (void)watch; }

#endif

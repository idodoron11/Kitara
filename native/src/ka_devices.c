#include "ka_devices.h"
#include "ka_cards.h"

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
        snprintf(device.sharedId, sizeof device.sharedId, "%s", device.id);
        device.isDefault = infos[i].isDefault != 0;
        if (count < capacity) devices[count] = device;
        count++;
    }
    return count;
}

/* ---------------------------------------------------------------- the same device in both modes */

#define CARD_PREFIX "hw:CARD="

/* The devices of the cards, for which the ids in shared mode are looked up. */
typedef struct card_ids { const ka_card_device* cards; ka_device* devices; int count; } card_ids;

static void on_sink(void* user, const char* sink, int card, int device)
{
    card_ids* ids = (card_ids*)user;
    for (int i = 0; i < ids->count; i++) {
        /* A server can have several outputs for one device; the first will do. */
        if (ids->cards[i].card == card && ids->cards[i].device == device && ids->devices[i].sharedId[0] == 0)
            snprintf(ids->devices[i].sharedId, sizeof ids->devices[i].sharedId, "%s", sink);
    }
}

static void find_shared_ids(ma_context* shared, card_ids* ids)
{
    if (shared->backend == ma_backend_pulseaudio) {
        ka_cards_read_sinks(shared, on_sink, ids);
    } else if (shared->backend == ma_backend_alsa) { /* miniaudio's own form: it finds the way to share the device */
        for (int i = 0; i < ids->count; i++)
            snprintf(ids->devices[i].sharedId, sizeof ids->devices[i].sharedId, ":%d,%d", ids->cards[i].card, ids->cards[i].device);
    }
}

/* All of them, for the caller to free. */
static int read_cards(ma_context* shared, ma_context* cards, ka_device** devices)
{
    ka_card_device* found;
    int count = ka_cards_read(cards, &found);
    *devices = count > 0 ? (ka_device*)calloc((size_t)count, sizeof **devices) : NULL;
    if (*devices) {
        card_ids ids = { found, *devices, count };
        for (int i = 0; i < count; i++) {
            snprintf((*devices)[i].id, sizeof (*devices)[i].id, "%s", found[i].id);
            snprintf((*devices)[i].name, sizeof (*devices)[i].name, "%s", found[i].name);
        }
        find_shared_ids(shared, &ids);
    }
    free(found);
    return *devices ? count : 0;
}

int ka_devices_is_card(const char* id) { return strncmp(id, CARD_PREFIX, sizeof CARD_PREFIX - 1) == 0; }

int ka_devices_list_cards(ma_context* shared, ma_context* cards, ka_device* devices, int capacity)
{
    ka_device* found;
    ma_device_info* infos;
    ma_uint32 infoCount = 0;
    char defaultId[sizeof found->id] = "";
    int count = read_cards(shared, cards, &found);
    if (count > 0 && ma_context_get_devices(shared, &infos, &infoCount, NULL, NULL) == MA_SUCCESS)
        for (ma_uint32 i = 0; i < infoCount; i++) if (infos[i].isDefault) write_id(shared->backend, &infos[i].id, defaultId, sizeof defaultId);
    for (int i = 0; i < count; i++) {
        found[i].isDefault = defaultId[0] != 0 && strcmp(found[i].sharedId, defaultId) == 0;
        if (i < capacity) devices[i] = found[i];
    }
    free(found);
    return count;
}

int ka_devices_find_shared(ma_context* shared, ma_context* cards, const char* cardId, char* id, size_t size)
{
    ka_device* found;
    int isFound = 0, count = read_cards(shared, cards, &found);
    for (int i = 0; i < count && !isFound; i++)
        if (strcmp(found[i].id, cardId) == 0 && found[i].sharedId[0] != 0) isFound = !copy_id(id, size, found[i].sharedId);
    free(found);
    return !isFound;
}

int ka_devices_find_card(ma_context* shared, ma_context* cards, const char* sharedId, char* id, size_t size)
{
    ka_device* found;
    int isFound = 0, count = read_cards(shared, cards, &found);
    for (int i = 0; i < count && !isFound; i++)
        if (strcmp(found[i].sharedId, sharedId) == 0 && *sharedId != 0) isFound = !copy_id(id, size, found[i].id);
    free(found);
    return !isFound;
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
    switch (backend) {
    case ma_backend_wasapi:     return isExclusive ? 2 * periodFrames * periods : 0; /* two whole buffers take turns, and a stop waits for part of one at most */
    case ma_backend_pulseaudio: return periodFrames; /* miniaudio has the server hold one, whatever the number is */
    case ma_backend_alsa:       return periodFrames * periods;
    default:                    return 0; /* the others play it out */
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

/* The playback devices of the system: listing them, their ids as text, and hearing that another one has
 * become the default or that one has gone. */
#ifndef KA_DEVICES_H
#define KA_DEVICES_H

#include "kitara_audio.h"
#include "miniaudio.h"

/* Fills up to capacity devices and returns how many there are, or a ka_result below 0. */
int ka_devices_list(ma_context* context, ka_device* devices, int capacity);

/* On Linux exclusive mode has devices of its own: those of the sound cards, which ALSA opens, while shared mode has those of
 * the sound server. `cards` is the context for the first and `shared` the one for the second; they can be the same. This
 * lists the first. No device is opened. */
int ka_devices_list_cards(ma_context* shared, ma_context* cards, ka_device* devices, int capacity);
/* Fills in cardId for devices of shared mode, as far as anybody says. */
void ka_devices_find_cards(ma_context* shared, ma_context* cards, ka_device* devices, int count);
/* Whether it is the id of one of those. */
int ka_devices_is_card(const char* id);
/* Turns the id that a device has in one mode into that in the other. In shared mode a device of a card can
 * be there more than once: that is the default one, or else the first. They return 0, or nonzero when there is none. */
int ka_devices_find_shared(ma_context* shared, ma_context* cards, const char* cardId, char* id, size_t size);
int ka_devices_find_card(ma_context* shared, ma_context* cards, const char* sharedId, char* id, size_t size);

/* The id for miniaudio of a device with this id as listed. Returns 0, or nonzero when no device can have it. */
int ka_devices_find_id(ma_backend backend, const char* text, ma_device_id* id);

/* The default device now. Returns 0, or nonzero when there is none. */
int ka_devices_get_default(ma_context* context, ma_device_info* info);

/* Whether what was opened on the default device does not play as that wants any more. openedId and openedRate are
 * the default device's by the time of the opening, internalRate is what the stream has now, and info is the
 * default device now, or NULL when there is none. */
int ka_devices_has_default_moved(ma_backend backend, const ma_device_id* openedId, uint32_t openedRate, uint32_t internalRate, const ma_device_info* info);

/* How many frames that a device has taken may not be heard any more when it is stopped or closed: how many more it has to take first. */
uint32_t ka_devices_lost_on_close(ma_backend backend, int isExclusive, uint32_t periodFrames, uint32_t periods);

/* Tells what happens to the devices where miniaudio does not do so itself: on Windows. `default_changed` is called when
 * another device is the default one, and `one_left` when any device may have gone. That is on a thread of the
 * system's, which must not be held up, and where a device must not be stopped or closed. NULL elsewhere, or
 * without memory. When Windows refuses, it never calls. */
typedef struct ka_device_watch ka_device_watch;
ka_device_watch* ka_device_watch_start(ma_backend backend, void (*default_changed)(void* user), void (*one_left)(void* user), void* user);
/* When it returns, nothing is called any more. NULL is fine. */
void ka_device_watch_stop(ka_device_watch* watch);
/* Whether the system no longer has this device ready to play: unplugged, disabled or removed. Any thread. It asks the system. */
int ka_device_watch_is_gone(ka_device_watch* watch, const ma_device_id* id);
/* Gives the system a moment, before asking again. */
void ka_device_watch_wait(uint32_t milliseconds);

#if defined(_WIN32)
/* What it asks about the devices. A test puts its own there, and the first one back before the watch stops. */
struct IMMDeviceEnumerator** ka_device_watch_enumerator(ka_device_watch* watch);
#endif

#endif

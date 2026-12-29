/* The playback devices of the system: listing them, their ids as text, and hearing that another one has
 * become the default. */
#ifndef KA_DEVICES_H
#define KA_DEVICES_H

#include "kitara_audio.h"
#include "miniaudio.h"

/* Fills up to capacity devices and returns how many there are, or a ka_result below 0. */
int ka_devices_list(ma_context* context, ka_device* devices, int capacity);

/* The id for miniaudio of a device with this id as listed. Returns 0, or nonzero when no device can have it. */
int ka_devices_find_id(ma_backend backend, const char* text, ma_device_id* id);

/* The default device now. Returns 0, or nonzero when there is none. */
int ka_devices_get_default(ma_context* context, ma_device_info* info);

/* Tells when the default device changes, where miniaudio does not do so itself: on Windows. `changed` is called on
 * a thread of the system's, where a device must not be stopped or closed. NULL elsewhere, or when it can't. */
typedef struct ka_default_watch ka_default_watch;
ka_default_watch* ka_default_watch_start(ma_backend backend, void (*changed)(void* user), void* user);
/* When it returns, `changed` is not called any more. NULL is fine. */
void ka_default_watch_stop(ka_default_watch* watch);

#endif

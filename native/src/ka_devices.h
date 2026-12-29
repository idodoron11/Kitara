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

/* Whether what was opened on the default device does not play as that wants any more. openedId and openedRate are
 * the default device's by the time of the opening, internalRate is what the stream has now, and info is the
 * default device now, or NULL when there is none. */
int ka_devices_has_default_moved(ma_backend backend, const ma_device_id* openedId, uint32_t openedRate, uint32_t internalRate, const ma_device_info* info);

/* How many frames that a device has taken are not heard any more when it is closed. */
uint32_t ka_devices_lost_on_close(ma_backend backend, uint32_t periodFrames, uint32_t periods);

/* Tells when the default device changes, where miniaudio does not do so itself: on Windows. `changed` is called on
 * a thread of the system's, where a device must not be stopped or closed. NULL elsewhere, or without memory. When
 * Windows refuses, it never calls. */
typedef struct ka_default_watch ka_default_watch;
ka_default_watch* ka_default_watch_start(ma_backend backend, void (*changed)(void* user), void* user);
/* When it returns, `changed` is not called any more. NULL is fine. */
void ka_default_watch_stop(ka_default_watch* watch);

#endif

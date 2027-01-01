/* The inside of an output that the tests need to act as the system does: what miniaudio and Windows call,
 * and what they read. The library itself exports none of it. */
#ifndef KA_OUTPUT_H
#define KA_OUTPUT_H

#include "ka_devices.h"
#include "kitara_audio.h"
#include "miniaudio.h"

/* How a device is opened: NULL for the default one. The rate is for exclusive mode only; 0 is the device's own. */
ma_device_config ka_output_device_config(ka_output* output, uint32_t channels, const ma_device_id* id, int exclusive, uint32_t sampleRate);
/* The open device. */
ma_device* ka_output_device(ka_output* output);
ma_context* ka_output_context(ka_output* output);
ka_device_watch* ka_output_device_watch(ka_output* output);
/* Hears from the system what happens to its devices, where miniaudio doesn't for this backend. */
void ka_output_watch_devices(ka_output* output, ma_backend backend);
/* From here on this is the device whose loss counts; NULL for none. */
void ka_output_watch_for(ka_output* output, const ma_device_id* id);

#endif

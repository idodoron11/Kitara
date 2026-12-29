/* The inside of an output that the tests need to act as the system does: what miniaudio and Windows call,
 * and what they read. The library itself exports none of it. */
#ifndef KA_OUTPUT_H
#define KA_OUTPUT_H

#include "ka_devices.h"
#include "kitara_audio.h"
#include "miniaudio.h"

/* How a device is opened: NULL for the default one. */
ma_device_config ka_output_device_config(ka_output* output, uint32_t channels, const ma_device_id* id);
/* The open device. */
ma_device* ka_output_device(ka_output* output);
ma_context* ka_output_context(ka_output* output);
ka_default_watch* ka_output_default_watch(ka_output* output);

#endif

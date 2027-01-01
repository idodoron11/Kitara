/* The outputs of PulseAudio, or of PipeWire in its place, and the sound cards that they belong to. */
#ifndef KA_SINKS_H
#define KA_SINKS_H

#include "miniaudio.h"

/* Calls found for each output that is a device of a card, with ALSA's numbers for that. Returns nonzero when the server doesn't answer. */
typedef void (*ka_sink_found)(void* user, const char* sink, int card, int device);
int ka_sinks_read(ma_context* pulse, ka_sink_found found, void* user);

#endif

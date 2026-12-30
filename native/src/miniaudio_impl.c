/* miniaudio's implementation, compiled once. Only playback device I/O is used: decoding,
 * encoding, generation and the engine stay out of Kitara's wrapper. */
#define MINIAUDIO_IMPLEMENTATION
#define MA_NO_DECODING
#define MA_NO_ENCODING
#define MA_NO_GENERATION
#define MA_NO_RESOURCE_MANAGER
#define MA_NO_NODE_GRAPH
#define MA_NO_ENGINE
#include "miniaudio.h"
#include "ka_pulse_sinks.h" /* it needs what is only declared in there */

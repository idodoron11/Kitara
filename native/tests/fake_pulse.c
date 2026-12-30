#include "fake_pulse.h"

#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static fake_pulse_state g_fake;

fake_pulse_state* fake_pulse(void) { return &g_fake; }

/* As in PulseAudio's headers, as far as miniaudio reads them. */
typedef struct { int format; uint32_t rate; uint8_t channels; } pa_sample_spec;
typedef struct { uint8_t channels; int map[32]; } pa_channel_map;
typedef struct { uint8_t channels; uint32_t values[32]; } pa_cvolume;
typedef struct { uint32_t maxlength, tlength, prebuf, minreq, fragsize; } pa_buffer_attr;
typedef struct {
    const char* name;
    uint32_t index;
    const char* description;
    pa_sample_spec sample_spec;
    pa_channel_map channel_map;
    uint32_t owner_module;
    pa_cvolume volume;
    int mute;
    uint32_t monitor_source;
    const char* monitor_source_name;
    uint64_t latency;
    const char* driver;
    int flags;
    const void* proplist;
    uint64_t configured_latency;
    uint32_t base_volume;
    int state;
    uint32_t n_volume_steps, card, n_ports;
    void** ports;
    void* active_port;
    uint8_t n_formats;
    void** formats;
} pa_sink_info;
typedef void (*sink_callback)(void* context, const pa_sink_info* info, int end, void* user);
typedef void (*source_callback)(void* context, const void* info, int end, void* user);
typedef void (*success_callback)(void* stream, int success, void* user);
typedef struct { pa_sample_spec spec; pa_channel_map map; pa_buffer_attr attributes; } pa_stream;

static int g_something; /* what a pointer to an object without anything in it points to */

void* pa_mainloop_new(void) { return &g_something; }
void pa_mainloop_free(void* loop) { (void)loop; }
void* pa_mainloop_get_api(void* loop) { return loop; }
int pa_mainloop_iterate(void* loop, int block, int* result) { (void)loop; (void)block; (void)result; return -1; } /* nothing is ever waited for */
void pa_mainloop_wakeup(void* loop) { (void)loop; }

void* pa_context_new(void* api, const char* name) { (void)api; (void)name; return &g_something; }
void pa_context_unref(void* context) { (void)context; }
int pa_context_connect(void* context, const char* server, int flags, const void* spawn) { (void)context; (void)server; (void)flags; (void)spawn; return g_fake.isRunning ? 0 : -6; }
void pa_context_disconnect(void* context) { (void)context; }
int pa_context_get_state(void* context) { (void)context; return g_fake.isRunning ? 4 : 5; }

static void tell(int i, void* context, sink_callback callback, void* user)
{
    pa_sink_info info;
    memset(&info, 0, sizeof info);
    info.name = g_fake.sinks[i].name;
    info.index = (uint32_t)i;
    info.description = g_fake.sinks[i].description;
    info.sample_spec.format = 5; /* float */
    info.sample_spec.rate = 48000;
    info.sample_spec.channels = info.channel_map.channels = 2;
    info.proplist = &g_fake.sinks[i];
    callback(context, &info, 0, user);
}

const char* pa_proplist_gets(const void* properties, const char* key)
{
    const fake_pulse_sink* sink = properties;
    return strcmp(key, "alsa.card") == 0 ? sink->card : strcmp(key, "alsa.device") == 0 ? sink->device : NULL;
}

void* pa_context_get_sink_info_list(void* context, sink_callback callback, void* user)
{
    if (!g_fake.isRunning) return NULL;
    for (int i = 0; i < g_fake.sinkCount; i++) tell(i, context, callback, user);
    callback(context, NULL, 1, user);
    return &g_something;
}

void* pa_context_get_sink_info_by_name(void* context, const char* name, sink_callback callback, void* user)
{
    if (!g_fake.isRunning) return NULL;
    for (int i = 0; i < g_fake.sinkCount; i++) {
        if (name ? strcmp(name, g_fake.sinks[i].name) != 0 : i != g_fake.defaultSink) continue;
        tell(i, context, callback, user);
        break;
    }
    callback(context, NULL, 1, user);
    return &g_something;
}

void* pa_context_get_source_info_list(void* context, source_callback callback, void* user) { callback(context, NULL, 1, user); return &g_something; }
void* pa_context_get_source_info_by_name(void* context, const char* name, source_callback callback, void* user) { (void)name; return pa_context_get_source_info_list(context, callback, user); }
void pa_operation_unref(void* operation) { (void)operation; }
int pa_operation_get_state(const void* operation) { (void)operation; return 1; } /* done */

void* pa_channel_map_init_extend(pa_channel_map* map, unsigned int channels, int kind)
{
    (void)kind;
    map->channels = (uint8_t)channels;
    for (unsigned int i = 0; i < channels; i++) map->map[i] = (int)i + 1;
    return map;
}

pa_stream* pa_stream_new(void* context, const char* name, const pa_sample_spec* spec, const pa_channel_map* map)
{
    pa_stream* stream = calloc(1, sizeof *stream);
    (void)context; (void)name;
    stream->spec = *spec;
    stream->map = *map;
    g_fake.streams++;
    return stream;
}

void pa_stream_unref(pa_stream* stream) { free(stream); g_fake.streams--; }

int pa_stream_connect_playback(pa_stream* stream, const char* sink, const pa_buffer_attr* attributes, int flags, const void* volume, void* sync)
{
    (void)flags; (void)volume; (void)sync;
    snprintf(g_fake.opened, sizeof g_fake.opened, "%s", sink ? sink : "(default)");
    stream->attributes = *attributes;
    return 0;
}

int pa_stream_disconnect(pa_stream* stream) { (void)stream; return 0; }
int pa_stream_get_state(const pa_stream* stream) { (void)stream; return 2; } /* ready */
const pa_sample_spec* pa_stream_get_sample_spec(pa_stream* stream) { return &stream->spec; }
const pa_channel_map* pa_stream_get_channel_map(pa_stream* stream) { return &stream->map; }
const pa_buffer_attr* pa_stream_get_buffer_attr(pa_stream* stream) { return &stream->attributes; }
void pa_stream_set_write_callback(pa_stream* stream, void* callback, void* user) { (void)stream; (void)callback; (void)user; }
void pa_stream_set_suspended_callback(pa_stream* stream, void* callback, void* user) { (void)stream; (void)callback; (void)user; }
void pa_stream_set_moved_callback(pa_stream* stream, void* callback, void* user) { (void)stream; (void)callback; (void)user; }
int pa_stream_is_suspended(const pa_stream* stream) { (void)stream; return 0; }
size_t pa_stream_writable_size(const pa_stream* stream) { (void)stream; return 0; }
void* pa_stream_cork(pa_stream* stream, int cork, success_callback callback, void* user) { (void)cork; callback(stream, 1, user); return &g_something; }

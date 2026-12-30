/* Which outputs of PulseAudio are which devices of the sound cards. miniaudio reads only their names, though PulseAudio,
 * and PipeWire in its place, also says that. miniaudio_impl.c includes this behind miniaudio's implementation, whose
 * declarations of PulseAudio it needs; nothing else does. */
#include "ka_cards.h"

#include <limits.h>
#include <stdlib.h>

#if defined(MA_HAS_PULSEAUDIO)

typedef const char* (*ka_pa_proplist_gets_proc)(const void* proplist, const char* key);

typedef struct ka_sink_reader {
    ka_pa_proplist_gets_proc gets;
    ka_sink_found found;
    void* user;
} ka_sink_reader;

/* A number in the properties; -1 for none. */
static int ka_sink_number(const ka_sink_reader* reader, const ma_pa_sink_info* sink, const char* key)
{
    const char* text = sink->proplist ? reader->gets(sink->proplist, key) : NULL;
    char* end;
    long number;
    if (!text) return -1;
    number = strtol(text, &end, 10);
    return end == text || *end != 0 || number < 0 || number > INT_MAX ? -1 : (int)number;
}

static void ka_on_sink(ma_pa_context* context, const ma_pa_sink_info* sink, int endOfList, void* user)
{
    const ka_sink_reader* reader = (const ka_sink_reader*)user;
    int card, device;
    (void)context;
    if (endOfList || !sink || !sink->name) return;
    card = ka_sink_number(reader, sink, "alsa.card");
    device = ka_sink_number(reader, sink, "alsa.device");
    if (card >= 0 && device >= 0) reader->found(reader->user, sink->name, card, device);
}

int ka_cards_read_sinks(ma_context* pulse, ka_sink_found found, void* user)
{
    ka_sink_reader reader;
    reader.gets = (ka_pa_proplist_gets_proc)ma_dlsym(ma_context_get_log(pulse), pulse->pulse.pulseSO, "pa_proplist_gets");
    reader.found = found;
    reader.user = user;
    if (!reader.gets) return 1;
    return ma_wait_for_operation_and_unref__pulse(pulse, pulse->pulse.pMainLoop,
        ((ma_pa_context_get_sink_info_list_proc)pulse->pulse.pa_context_get_sink_info_list)((ma_pa_context*)pulse->pulse.pPulseContext, ka_on_sink, &reader)) != MA_SUCCESS;
}

#else

int ka_cards_read_sinks(ma_context* pulse, ka_sink_found found, void* user)
{
    (void)pulse; (void)found; (void)user;
    return 1;
}

#endif

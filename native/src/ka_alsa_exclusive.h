/* How a sound card is opened with ALSA in exclusive mode. miniaudio itself takes the nearest format, rate and number
 * of channels, and converts to those. cmake/patch_miniaudio.cmake puts this in its implementation, before the
 * functions that open a device; nothing else includes it. */

/* SND_PCM_NONBLOCK, which miniaudio has no name for: a card that is in use says so. Else opening it waits until it is free. */
#define KA_SND_PCM_NONBLOCK 1

/* Whether a device is opened like that: also one that shared mode names by its card (":0,0"), as miniaudio opens the card itself
 * when it can't be shared. */
static ma_bool32 ka_opens_without_waiting(ma_share_mode shareMode, const ma_device_id* id)
{
    return shareMode == ma_share_mode_exclusive || (id != NULL && id->alsa[0] == ':');
}

/* How much has to be written before a card starts by itself: two periods, as in shared mode, but no more than there surely is room for. With only two
 * periods in its buffer, miniaudio waits for that room (availMin) before the buffer is full. */
static ma_snd_pcm_uframes_t ka_start_threshold(ma_snd_pcm_uframes_t period, ma_uint32 periods, ma_snd_pcm_uframes_t availMin)
{
    ma_snd_pcm_uframes_t reachable = period * periods - availMin;
    return reachable < period * 2 ? reachable : period * 2;
}

/* Narrows params, which describe what the card can do, down to one format. Returns 0, or an error of ALSA's. */
static int ka_try_alsa_format(ma_context* context, ma_snd_pcm_t* pcm, ma_snd_pcm_hw_params_t* params, ma_snd_pcm_format_t format, unsigned int channels, unsigned int rate)
{
    unsigned int nearest = MA_DEFAULT_SAMPLE_RATE;
    int error = ((ma_snd_pcm_hw_params_any_proc)context->alsa.snd_pcm_hw_params_any)(pcm, params);
    if (error >= 0) error = ((ma_snd_pcm_hw_params_set_access_proc)context->alsa.snd_pcm_hw_params_set_access)(pcm, params, MA_SND_PCM_ACCESS_RW_INTERLEAVED);
    if (error >= 0) error = ((ma_snd_pcm_hw_params_set_format_proc)context->alsa.snd_pcm_hw_params_set_format)(pcm, params, format);
    if (error >= 0) error = ((ma_snd_pcm_hw_params_set_channels_proc)context->alsa.snd_pcm_hw_params_set_channels)(pcm, params, channels);
    if (error < 0) return error;
    return rate != 0
        ? ((ma_snd_pcm_hw_params_set_rate_proc)context->alsa.snd_pcm_hw_params_set_rate)(pcm, params, rate, 0)
        : ((ma_snd_pcm_hw_params_set_rate_near_proc)context->alsa.snd_pcm_hw_params_set_rate_near)(pcm, params, &nearest, NULL);
}

/* The fewest channels above two that the card takes; 0 for none. */
static unsigned int ka_more_alsa_channels(ma_context* context, ma_snd_pcm_t* pcm, ma_snd_pcm_hw_params_t* params)
{
    unsigned int least = 3, most = MA_MAX_CHANNELS, channels = 0;
    if (((ma_snd_pcm_hw_params_any_proc)context->alsa.snd_pcm_hw_params_any)(pcm, params) < 0) return 0;
    if (((ma_snd_pcm_hw_params_set_channels_minmax_proc)context->alsa.snd_pcm_hw_params_set_channels_minmax)(pcm, params, &least, &most) < 0) return 0;
    return ((ma_snd_pcm_hw_params_get_channels_min_proc)context->alsa.snd_pcm_hw_params_get_channels_min)(params, &channels) < 0 ? 0 : channels;
}

/* Leaves in params the deepest integer format that the card takes at the rate asked for, never at another one. A card
 * has no rate of its own: for 0 it is the nearest to 48000. It is for stereo if the card takes that, else for the fewest channels above. */
static ma_result ka_find_alsa_format(ma_context* context, ma_snd_pcm_t* pcm, ma_snd_pcm_hw_params_t* params, unsigned int rate, ma_snd_pcm_format_t* found)
{
    static const ma_snd_pcm_format_t depths[] = { MA_SND_PCM_FORMAT_S32_LE, MA_SND_PCM_FORMAT_S24_3LE, MA_SND_PCM_FORMAT_S24_LE, MA_SND_PCM_FORMAT_S16_LE };
    unsigned int channels[2];
    channels[0] = 2;
    channels[1] = ka_more_alsa_channels(context, pcm, params);
    for (int c = 0; c < (channels[1] != 0 ? 2 : 1); c++) {
        for (size_t d = 0; d < ma_countof(depths); d++) {
            int error = ka_try_alsa_format(context, pcm, params, depths[d], channels[c], rate);
            if (error >= 0) {
                *found = depths[d];
                return MA_SUCCESS;
            }
            if (error == -ENODEV) return ma_result_from_errno(ENODEV); /* it was unplugged just now */
        }
    }
    return MA_FORMAT_NOT_SUPPORTED;
}

/* Whether the first two channels are the front left and right ones. Many cards with more channels don't say. */
static ma_bool32 ka_is_front_first(const ma_snd_pcm_chmap_t* map)
{
    const unsigned int* position = map != NULL ? map->pos : NULL;
    return position != NULL && map->channels >= 2 && position[0] == MA_SND_CHMAP_FL && position[1] == MA_SND_CHMAP_FR;
}

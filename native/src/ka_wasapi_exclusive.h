/* Which format a device is opened with in WASAPI's exclusive mode. miniaudio itself takes the device's default
 * format, whatever rate is asked for, and on some devices that is only 16 bits deep. cmake/patch_miniaudio.cmake
 * puts this in its implementation, just before the function that opens a device; nothing else includes it. */

/* An answer that is about the device, so asking for another format changes nothing. */
static ma_bool32 ka_is_about_the_device(HRESULT hr)
{
    return hr == MA_AUDCLNT_E_DEVICE_IN_USE || hr == MA_AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED
        || hr == MA_AUDCLNT_E_DEVICE_INVALIDATED || hr == MA_AUDCLNT_E_SERVICE_NOT_RUNNING;
}

/* Finds the deepest format that the device takes at the rate asked for, or at its own one for 0; never another
 * rate. `own` is the device's default format. S_OK, or why there is none. */
static HRESULT ka_find_exclusive_format(const ma_device_init_internal_data__wasapi* data, const MA_WAVEFORMATEX* own, MA_WAVEFORMATEXTENSIBLE* found)
{
    static const struct { WORD container, valid; ma_bool32 isFloat; } depths[] = {
        { 32, 24, MA_FALSE }, { 24, 24, MA_FALSE }, { 32, 32, MA_FALSE }, { 16, 16, MA_FALSE }, { 32, 32, MA_TRUE }
    };
    DWORD rate = data->sampleRateIn != 0 ? data->sampleRateIn : own->nSamplesPerSec;
    ma_bool32 isExtensible = own->wFormatTag == WAVE_FORMAT_EXTENSIBLE;
    /* As many channels as Kitara has come first, so that nothing is mixed for more speakers. */
    WORD channels[2];
    channels[0] = (WORD)data->channelsIn;
    channels[1] = own->nChannels;
    for (int c = channels[0] == 0 || channels[0] == channels[1]; c < 2; c++) {
        DWORD mask = c == 1 && isExtensible ? ((const MA_WAVEFORMATEXTENSIBLE*)own)->dwChannelMask : channels[c] == 2 ? 3u : channels[c] == 1 ? 4u : 0u;
        for (size_t d = 0; d < ma_countof(depths); d++) {
            MA_WAVEFORMATEXTENSIBLE wf;
            HRESULT hr;
            MA_ZERO_OBJECT(&wf);
            wf.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
            wf.nChannels = channels[c];
            wf.nSamplesPerSec = rate;
            wf.wBitsPerSample = depths[d].container;
            wf.nBlockAlign = (WORD)(wf.nChannels * wf.wBitsPerSample / 8);
            wf.nAvgBytesPerSec = wf.nSamplesPerSec * wf.nBlockAlign;
            wf.cbSize = sizeof(MA_WAVEFORMATEXTENSIBLE) - sizeof(MA_WAVEFORMATEX);
            wf.Samples.wValidBitsPerSample = depths[d].valid;
            wf.dwChannelMask = mask;
            wf.SubFormat = depths[d].isFloat ? MA_GUID_KSDATAFORMAT_SUBTYPE_IEEE_FLOAT : MA_GUID_KSDATAFORMAT_SUBTYPE_PCM;
            hr = ma_IAudioClient_IsFormatSupported(data->pAudioClient, MA_AUDCLNT_SHAREMODE_EXCLUSIVE, (const MA_WAVEFORMATEX*)&wf, NULL);
            if (hr == S_OK) *found = wf;
            if (hr == S_OK || ka_is_about_the_device(hr)) return hr;
        }
    }

    return MA_AUDCLNT_E_UNSUPPORTED_FORMAT;
}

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
 * rate. It is for stereo if the device takes that, else for as many channels as the device has, of which the first two
 * are the front left and right ones; one that doesn't say so is refused, as nobody knows where its sound would be.
 * `own` is the device's default format. S_OK, or why there is none. */
static HRESULT ka_find_exclusive_format(const ma_device_init_internal_data__wasapi* data, const MA_WAVEFORMATEX* own, MA_WAVEFORMATEXTENSIBLE* found)
{
    static const struct { WORD container, valid; ma_bool32 isFloat; } depths[] = {
        { 32, 32, MA_FALSE }, { 32, 24, MA_FALSE }, { 24, 24, MA_FALSE }, { 16, 16, MA_FALSE }, { 32, 32, MA_TRUE }
    };
    DWORD rate = data->sampleRateIn != 0 ? data->sampleRateIn : own->nSamplesPerSec;
    /* The channels are in the order of the bits in the mask, and these are its lowest ones. */
    const DWORD front = SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT;
    DWORD ownMask = own->wFormatTag == WAVE_FORMAT_EXTENSIBLE ? ((const MA_WAVEFORMATEXTENSIBLE*)own)->dwChannelMask : 0;
    WORD channels[2] = { 2, own->nChannels };
    DWORD masks[2] = { front, ownMask };
    for (int c = 0; c < (own->nChannels > 2 && (ownMask & front) == front ? 2 : 1); c++) {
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
            wf.dwChannelMask = masks[c];
            wf.SubFormat = depths[d].isFloat ? MA_GUID_KSDATAFORMAT_SUBTYPE_IEEE_FLOAT : MA_GUID_KSDATAFORMAT_SUBTYPE_PCM;
            hr = ma_IAudioClient_IsFormatSupported(data->pAudioClient, MA_AUDCLNT_SHAREMODE_EXCLUSIVE, (const MA_WAVEFORMATEX*)&wf, NULL);
            if (hr == S_OK) *found = wf;
            if (hr == S_OK || ka_is_about_the_device(hr)) return hr;
        }
    }

    return MA_AUDCLNT_E_UNSUPPORTED_FORMAT;
}

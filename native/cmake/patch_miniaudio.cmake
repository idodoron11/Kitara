# Writes miniaudio.h with Kitara's changes for exclusive mode: a device is opened at the rate that is asked for, in its deepest
# format, or not at all, and a failure says why (src/ka_wasapi_exclusive.h, src/ka_alsa_exclusive.h). And on Windows no device is
# asked about exclusive mode unless it is to be opened in it: miniaudio does so to describe a device, whenever it opens
# one. Otherwise shared mode and the other systems get miniaudio as it is. Each change must fit exactly once: with a
# miniaudio that it doesn't fit, the build stops here. docs/adr/0006 says why miniaudio is changed at all.
function(kitara_patch_miniaudio source target)
  file(READ "${source}" text)

  function(change what from to)
    string(FIND "${text}" "${from}" first)
    string(FIND "${text}" "${from}" last REVERSE)
    if(first EQUAL -1 OR NOT first EQUAL last)
      message(FATAL_ERROR "miniaudio can't be patched: the place to ${what} is not there exactly once in ${source}. "
        "Adapt native/cmake/patch_miniaudio.cmake to this version.")
    endif()
    string(REPLACE "${from}" "${to}" text "${text}")
    set(text "${text}" PARENT_SCOPE)
  endfunction()

  set(opens "static ma_result ma_device_init_internal__wasapi(ma_context* pContext, ma_device_type deviceType, const ma_device_id* pDeviceID, ma_device_init_internal_data__wasapi* pData)\n{\n")
  change("add the search for a format" "${opens}" "#include \"ka_wasapi_exclusive.h\"\n\n${opens}")

  change("search for a format"
"                hr = ma_IAudioClient_IsFormatSupported((ma_IAudioClient*)pData->pAudioClient, MA_AUDCLNT_SHAREMODE_EXCLUSIVE, pActualFormat, NULL);
                if (SUCCEEDED(hr)) {
                    MA_COPY_MEMORY(&wf, pActualFormat, sizeof(MA_WAVEFORMATEXTENSIBLE));
                }
"
"                hr = ka_find_exclusive_format(pData, pActualFormat, &wf);
")

  change("say why there is no format"
"            shareMode = MA_AUDCLNT_SHAREMODE_EXCLUSIVE;
            result = MA_SUCCESS;
        } else {
            result = MA_SHARE_MODE_NOT_SUPPORTED;
"
"            shareMode = MA_AUDCLNT_SHAREMODE_EXCLUSIVE;
            result = MA_SUCCESS;
        } else {
            result = FAILED(hr) ? ma_result_from_HRESULT(hr) : MA_SHARE_MODE_NOT_SUPPORTED;
")

  change("ask no device about exclusive mode only to describe it"
"    #if defined(MA_WIN32_DESKTOP) || defined(MA_WIN32_GDK)
    {
        ma_IPropertyStore *pProperties;

        /*
        The first thing to do is get the format"
"    #if 0
    {
        ma_IPropertyStore *pProperties;

        /*
        The first thing to do is get the format")

  # From here on: ALSA.
  change("have room for the place of 24 bits"
"            ma_bool8 isUsingMMapPlayback;
            ma_bool8 isUsingMMapCapture;
        } alsa;
"
"            ma_bool8 isUsingMMapPlayback;
            ma_bool8 isUsingMMapCapture;
            ma_bool8 isLow24Playback; /* Kitara's: the samples are to be at the low end of 32 bits */
        } alsa;
")

  set(opens "static ma_result ma_context_open_pcm__alsa(ma_context* pContext, ma_share_mode shareMode, ma_device_type deviceType, const ma_device_id* pDeviceID, int openMode, ma_snd_pcm_t** ppPCM)
{
    ma_snd_pcm_t* pPCM;
    ma_snd_pcm_stream_t stream;

    MA_ASSERT(pContext != NULL);
    MA_ASSERT(ppPCM != NULL);
")
  change("open a card without waiting for it" "${opens}" "#include \"ka_alsa_exclusive.h\"

${opens}
    if (ka_opens_without_waiting(shareMode, pDeviceID)) {
        openMode |= KA_SND_PCM_NONBLOCK;
    }
")

  # Once it is open, miniaudio's thread writes to it as to any other.
  set(opened "    result = ma_context_open_pcm__alsa(pDevice->pContext, pDescriptor->shareMode, deviceType, pDescriptor->pDeviceID, openMode, &pPCM);
    if (result != MA_SUCCESS) {
        return result;
    }
")
  change("wait for a card that is open" "${opened}" "${opened}    if (ka_opens_without_waiting(pDescriptor->shareMode, pDescriptor->pDeviceID)) {
        ((ma_snd_pcm_nonblock_proc)pDevice->pContext->alsa.snd_pcm_nonblock)(pPCM, 0);
    }
")

  # What is left in pHWParams then is one format, and miniaudio finds that as the nearest one to anything.
  change("search for a card's format"
"    Most important properties first. The documentation for OSS (yes, I know this is ALSA!) recommends format, channels, then sample rate. I can't
    find any documentation for ALSA specifically, so I'm going to copy the recommendation for OSS.
    */
"
"    Most important properties first. The documentation for OSS (yes, I know this is ALSA!) recommends format, channels, then sample rate. I can't
    find any documentation for ALSA specifically, so I'm going to copy the recommendation for OSS.
    */
    if (pDescriptor->shareMode == ma_share_mode_exclusive) {
        result = ka_find_alsa_format(pDevice->pContext, pPCM, pHWParams, pDescriptor->sampleRate, &formatALSA);
        if (result != MA_SUCCESS) {
            ma_free(pHWParams, &pDevice->pContext->allocationCallbacks);
            ((ma_snd_pcm_close_proc)pDevice->pContext->alsa.snd_pcm_close)(pPCM);
            return result;
        }
    }
")

  change("take 24 bits at the low end of 32"
"        internalFormat = ma_format_from_alsa(formatALSA);
"
"        internalFormat = ma_format_from_alsa(formatALSA);
        if (pDescriptor->shareMode == ma_share_mode_exclusive && formatALSA == MA_SND_PCM_FORMAT_S24_LE) {
            internalFormat = ma_format_s32;
            pDevice->alsa.isLow24Playback = MA_TRUE;
        }
")

  change("refuse a card that doesn't say where its front speakers are"
"            pChmap = ((ma_snd_pcm_get_chmap_proc)pDevice->pContext->alsa.snd_pcm_get_chmap)(pPCM);
        }
"
"            pChmap = ((ma_snd_pcm_get_chmap_proc)pDevice->pContext->alsa.snd_pcm_get_chmap)(pPCM);
        }
        if (pDescriptor->shareMode == ma_share_mode_exclusive && internalChannels > 2 && !ka_is_front_first(pChmap)) {
            free(pChmap);
            ((ma_snd_pcm_close_proc)pDevice->pContext->alsa.snd_pcm_close)(pPCM);
            return MA_FORMAT_NOT_SUPPORTED;
        }
")

  change("let a card with two periods start"
"snd_pcm_sw_params_set_start_threshold)(pPCM, pSWParams, internalPeriodSizeInFrames*2);"
"snd_pcm_sw_params_set_start_threshold)(pPCM, pSWParams, pDescriptor->shareMode == ma_share_mode_exclusive ? ka_start_threshold(internalPeriodSizeInFrames, internalPeriods, ma_prev_power_of_2(internalPeriodSizeInFrames)) : internalPeriodSizeInFrames*2);")

  # Started with nothing to play, a card is past the first frames by the time they are written. By itself it starts when enough is written.
  change("let a card start with the first frames"
"        issue as documented inside ma_device_write__alsa().
        */
        resultALSA = "
"        issue as documented inside ma_device_write__alsa().
        */
        resultALSA = pDevice->playback.shareMode == ma_share_mode_exclusive ? 0 : ")

  # Only when it is another one, so that nothing is compiled again for the same.
  file(WRITE "${target}.new" "${text}")
  file(COPY_FILE "${target}.new" "${target}" ONLY_IF_DIFFERENT)
  file(REMOVE "${target}.new")
endfunction()

# Writes miniaudio.h with Kitara's changes for WASAPI's exclusive mode: the device is opened at the rate that is
# asked for, in its deepest format, or not at all, and a failure says why (src/ka_wasapi_exclusive.h). And no device is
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

  # Only when it is another one, so that nothing is compiled again for the same.
  file(WRITE "${target}.new" "${text}")
  file(COPY_FILE "${target}.new" "${target}" ONLY_IF_DIFFERENT)
  file(REMOVE "${target}.new")
endfunction()

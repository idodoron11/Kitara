# PROTOTYPE (audio engine spike) - throwaway.
# Patches miniaudio.h so WASAPI exclusive mode tries the *requested* sample rate
# (the track's rate) before falling back to the device's default format.
# Runtime switch: ka_wasapi_exclusive_prefer_requested_rate (0 = stock behaviour).
import sys, pathlib

src, dst = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2])
text = src.read_text(encoding="utf-8")

anchor = """                hr = ma_IAudioClient_IsFormatSupported((ma_IAudioClient*)pData->pAudioClient, MA_AUDCLNT_SHAREMODE_EXCLUSIVE, pActualFormat, NULL);
                if (SUCCEEDED(hr)) {
                    MA_COPY_MEMORY(&wf, pActualFormat, sizeof(MA_WAVEFORMATEXTENSIBLE));
                }
"""
patch = anchor + """
                /* KITARA PATCH: prefer the requested sample rate, and the deepest PCM format, in exclusive mode. */
                if (ka_wasapi_exclusive_prefer_requested_rate && pData->sampleRateIn != 0) {  /* also at the default rate: prefer 24-in-32 over a 16-bit default */
                    static const struct { WORD container; WORD valid; int isFloat; } kaCands[] = { {32,24,0}, {24,24,0}, {32,32,0}, {16,16,0}, {32,32,1} };
                    size_t kaI;
                    DWORD kaMask = (pActualFormat->wFormatTag == WAVE_FORMAT_EXTENSIBLE) ? ((MA_WAVEFORMATEXTENSIBLE*)pActualFormat)->dwChannelMask : (pActualFormat->nChannels == 2 ? 3 : 4);
                    for (kaI = 0; kaI < sizeof(kaCands)/sizeof(kaCands[0]); ++kaI) {
                        MA_WAVEFORMATEXTENSIBLE kaWf;
                        HRESULT kaHr;
                        MA_ZERO_OBJECT(&kaWf);
                        kaWf.wFormatTag      = WAVE_FORMAT_EXTENSIBLE;
                        kaWf.nChannels       = pActualFormat->nChannels;
                        kaWf.nSamplesPerSec  = pData->sampleRateIn;
                        kaWf.wBitsPerSample  = kaCands[kaI].container;
                        kaWf.nBlockAlign     = (WORD)(kaWf.nChannels * kaWf.wBitsPerSample / 8);
                        kaWf.nAvgBytesPerSec = kaWf.nSamplesPerSec * kaWf.nBlockAlign;
                        kaWf.cbSize          = 22;
                        kaWf.Samples.wValidBitsPerSample = kaCands[kaI].valid;
                        kaWf.dwChannelMask   = kaMask;
                        kaWf.SubFormat       = kaCands[kaI].isFloat ? MA_GUID_KSDATAFORMAT_SUBTYPE_IEEE_FLOAT : MA_GUID_KSDATAFORMAT_SUBTYPE_PCM;
                        kaHr = ma_IAudioClient_IsFormatSupported((ma_IAudioClient*)pData->pAudioClient, MA_AUDCLNT_SHAREMODE_EXCLUSIVE, (MA_WAVEFORMATEX*)&kaWf, NULL);
                        if (kaHr == S_OK) {
                            MA_COPY_MEMORY(&wf, &kaWf, sizeof(kaWf));
                            hr = S_OK;
                            break;
                        }
                    }
                }
"""
assert text.count(anchor) == 1, "anchor not found exactly once"
text = text.replace(anchor, patch)

# Declare the switch near the top of the implementation.
decl_anchor = "#if defined(MINIAUDIO_IMPLEMENTATION) || defined(MA_IMPLEMENTATION)\n"
idx = text.index(decl_anchor, text.index("#define MINIAUDIO_IMPLEMENTATION"))  # the main implementation guard
idx += len(decl_anchor)
text = text[:idx] + "int ka_wasapi_exclusive_prefer_requested_rate = 1;\n" + text[idx:]
dst.write_text(text, encoding="utf-8")
print("patched ->", dst)

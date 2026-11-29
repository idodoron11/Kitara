# PROTOTYPE: audio engine spike (throwaway, never merged)

Answers the musicbee-clone ticket *Audio engine spike* (`.scratch/kitara-build/issues/07-audio-engine-spike.md`):
does FFmpeg → C# DSP → native miniaudio output play the way Kitara needs?

## Shape under test

```
 C# producer thread                            native (kitara_audio.c)              OS
 ┌────────────────────────────┐   ka_write   ┌──────────────────────┐  callback  ┌────────┐
 │ FFmpeg decode (AutoGen)    │ ───────────▶ │ SPSC ring (ma_pcm_rb)│ ─────────▶ │ device │
 │ swresample/soxr → out rate │  float32     │ f32, ~1 s logical    │  memcpy;   │        │
 │ gapless: next track runs   │  interleaved │ survives device      │  exclusive:│        │
 │   straight on              │              │ close/open           │  exact s32 │        │
 │ crossfade: hold back tail, │              └──────────────────────┘            └────────┘
 │   equal-power mix          │
 └────────────────────────────┘   no managed code ever runs on the audio thread
```

- `native/kitara_audio.c`: the whole native side: device open/close/enumerate, ring, stats, exact f32→s32 for exclusive mode, macOS hog mode and nominal rate.
- `native/patch_miniaudio.py`: build-time patch: WASAPI exclusive mode tries the requested (track) rate and the deepest PCM format before the device default.
- `native/bitperfect_check.c`: shows that miniaudio's own f32→int conversion is not exact, while the wrapper's conversion is.
- `Spike/`: C# console app (`Decoder.cs` FFmpeg, `Player.cs` producer, `Program.cs` CLI).

## Run

Windows: `pwsh build.ps1`, then:

```
out\Spike.exe list
out\Spike.exe gen testaudio
out\Spike.exe play testaudio\tone48k-1.mp3 testaudio\tone48k-2.mp3 testaudio\tone48k-3.mp3      # gapless: one unbroken tone
out\Spike.exe play --crossfade 2000 testaudio\xfade-a-330hz.flac testaudio\xfade-b-880hz.flac
out\Spike.exe play --exclusive testaudio\tone44k-1.flac testaudio\hires-96k.flac                  # device follows track rate
out\Spike.exe play --exclusive --no-track-rate testaudio\tone44k-1.flac                           # stock miniaudio, for comparison
```

Keys while playing: `n` next track, `d` next output device, `g` GC stress on/off, `q` quit. `--auto` runs headless and prints a report.

## macOS handoff (for a Claude Code session on the Mac)

1. `brew install ffmpeg dotnet` (FFmpeg must be **9.x**; FFmpeg.AutoGen 9.0.1.1 needs libavcodec 63. If brew has another major, unpack a 9.1 shared build and set `KITARA_FFMPEG=<dir with the dylibs>`).
2. `./build.sh`. The macOS block in `kitara_audio.c` (`ka_mac_hog`, `ka_mac_set_rate`) has never been compiled; fix whatever breaks.
3. `out/Spike gen testaudio` (needs `ffmpeg` on PATH), then repeat the Windows runs with `--auto`:
   gapless per codec (`tone48k-{1,2,3}.{flac,mp3,m4a,opus}`, `tone44k-*`), crossfade, `--gc-stress`, `--switch-at 4` (plug in headphones / AirPods for a second device), `--skip-at 1.5`.
4. Hog mode: `out/Spike play --auto --exclusive testaudio/tone44k-1.flac testaudio/hires-96k.flac`. Record: does `ka_mac_hog` take ownership (pid = ours), does miniaudio's CoreAudio output still play while we hold hog mode, does the nominal rate follow the track (44.1 → 96 kHz), and do other apps go silent (play something in Music/Safari meanwhile).
5. Also: while *another* process holds hog mode (e.g. a second `Spike --exclusive`), what does a shared-mode `Spike play` get: an error, silence, or output?
6. Paste the `--auto` reports into the ticket under `## Comments` (musicbee-clone repo) and commit on this branch.

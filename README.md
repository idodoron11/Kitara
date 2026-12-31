# Kitara

Kitara is a free, open-source music manager and player for Windows, macOS and Linux.
It aims to match the feature set of a full desktop music manager: playback of every common
audio format, a large tagged library, static and smart playlists, format conversion,
CD ripping and burning, and syncing to phones and other devices.

> Status: early development. Kitara scans folders and files into a library, lists its music by
> artist and album, and plays it through the output device you choose, in shared mode or, on Windows
> and Linux, exclusively at the rate of the file or a fixed one. The Now Playing list has a queue,
> shuffle, repeat, a skip list and undo, and comes back after a restart. Tracks follow each other
> without a gap or in a crossfade, a pause and a stop fade out, and there is a volume, a larger buffer
> if you need one, and an equaliser with presets of your own. Hotkeys, header-bar buttons,
> fonts, language, and a light and a dark theme can be set in Preferences. There are no playlists, no
> tag editing, and no sorting or searching of the library yet.

## Build, test and run

You need the .NET 10 SDK (`global.json` pins it; any 10.0 feature band from 10.0.100 up works),
CMake 3.25 or later, the platform's C compiler and Git LFS (a few test media files, such as
MP3 and Speex samples FFmpeg cannot encode, are stored in LFS: run `git lfs pull` after cloning).
TagLib# is built from source from Kitara's fork, a submodule in `external/taglib-sharp`: clone with
`git clone --recurse-submodules`, or run `git submodule update --init` in an existing clone (not
`--recursive`: the fork's own nested samples submodule is not needed). Build the native wrapper (miniaudio output,
ring buffer, libebur128) and run its C tests first; `Kitara.Audio` copies the library from
`native/build/default/bin/`:

```sh
cmake --workflow --preset default   # run inside native/
```

On Windows CMake uses Visual Studio's generator; to use Ninja instead, set `CMAKE_GENERATOR=Ninja`
and run it from a Visual Studio developer prompt.

Kitara plays through its own audio-only FFmpeg, never a system copy. Fetch the pinned build
for your machine once (and again whenever `external/ffmpeg/pin.json` changes); it checks the
SHA-256 and unpacks into the gitignored `external/ffmpeg/dist/<rid>/`. On Windows, run it in Git Bash:

```sh
build/fetch-ffmpeg.sh            # or: build/fetch-ffmpeg.sh <rid>
```

```sh
dotnet build Kitara.slnx
dotnet test --solution Kitara.slnx
dotnet run --project src/Kitara.App
```

Kitara writes a daily log (`kitara-YYYY-MM-DD.log`, kept 14 days) to `%LOCALAPPDATA%\Kitara\Logs`
on Windows, `~/Library/Logs/Kitara` on macOS and `$XDG_STATE_HOME/kitara/logs` (default
`~/.local/state/kitara/logs`) on Linux. Set `KITARA_LOG_LEVEL` (`Trace`, `Debug`, `Information`,
`Warning`, `Error`, `Critical` or `None`) to change how much it logs; the default is `Information`.

Portable mode (Windows and Linux): put an empty file named `portable` beside the Kitara executable,
and Kitara keeps its settings, logs, default library and your equaliser presets in a `Data` folder beside it (`Data/Settings`,
`Data/Logs`, `Data/Library` and `Data/Equaliser`) instead of the user's folders, for example to run it from a USB stick.
macOS ignores the marker.

Equaliser presets that you save are `.sde` files, a text format that Winamp uses too, in the folder
`Equaliser`: in `%APPDATA%\Kitara` on Windows, `~/Library/Application Support/Kitara` on macOS and
`$XDG_CONFIG_HOME/kitara` (default `~/.config/kitara`) on Linux, or in `Data` in portable mode. Kitara makes the
folder when it saves the first one. Files copied into it, with 10 or 15 bands, are in the list once the
equaliser window is opened or comes to the front again; the log says why one was left out.

To check that longer translations fit, set `KITARA_PSEUDO_LOCALE=1`: the language list in
Edit ▸ Edit Preferences ▸ General then offers the pseudo-locale (en-XA), which the build generates
from the English strings: accented, at least 40 % longer and in brackets, so cut-off text and
strings left in code stand out. Pick it and restart; without the switch, Kitara is back in English.

Kitara follows each monitor's display scaling on Windows and macOS. On Linux it runs on X11 (or
XWayland) and takes its scaling from the desktop's `Xft.dpi` setting (144 for 150 %), which GNOME
and KDE set for fractional scaling and which it follows live. To give monitors different scalings,
set `AVALONIA_SCREEN_SCALE_FACTORS`, for example `DP-1=1.5;HDMI-1=1`.

Native AOT publish for your machine (needs the platform's C toolchain: Visual Studio's
"Desktop development with C++" workload on Windows, Xcode command-line tools on macOS,
`clang` and `zlib1g-dev` on Linux):

```sh
dotnet publish src/Kitara.App -c Release -r <rid>   # win-x64, osx-arm64, linux-x64, ...
```

CI tests every pull request on Windows x64, macOS arm64 and Linux x64 (any other branch: run it
by hand with `gh workflow run CI --ref <branch>`), and all six
targets (adding Windows arm64, macOS x64 and Linux arm64) on pushes to `main`. Each run uploads
an unsigned Native AOT build per target as `kitara-<rid>-<short sha>`; the run's summary says
how to open it (on macOS, clear the quarantine flag with `xattr -dr com.apple.quarantine Kitara.app`).

## Repository layout

| Path | Contents |
|---|---|
| `src/Kitara.App` | Avalonia app: composition root, views, view models. The only project that references Avalonia. |
| `src/Kitara.Platform` | Per-OS services (folders and the like). |
| `src/Kitara.{Fields,Tags,Library,Audio,Playback,Playlists,Settings,Layout}` | Core modules. They never reference Avalonia or Platform. |
| `native/` | The native wrapper (CMake): output rings (one per playing file, so they join without a gap), the sound processing in the audio callback (the equaliser, the volume, the fades and the crossfade), miniaudio output (miniaudio is patched for exclusive mode when it is configured: `cmake/patch_miniaudio.cmake`), capture output, and its C tests, on Linux also with stand-ins for ALSA and PulseAudio. |
| `tests/` | xUnit v3 test projects. |
| `tools/` | Developer tools, not shipped: a generator of big Libraries, benchmarks, and `Kitara.RandomPlayback`, which plays by random commands for hours without a sound or a window and reports underruns, faults and growing memory (its `Program.cs` says how). |
| `build/` | Packaging scripts and the macOS bundle's `Info.plist`. |
| `external/ffmpeg/` | Kitara's FFmpeg: `build.sh` (built and released by the FFmpeg workflow as `ffmpeg-<version>-k<n>`) and `pin.json` (the pinned release and its SHA-256 per RID). |
| `external/taglib-sharp/` | TagLib#, Kitara's fork ([idodoron11/Kitara-taglib](https://github.com/idodoron11/Kitara-taglib)), as a submodule pinned to a commit on its `kitara` branch (cut from `TaglibSharp-2.3.0.0`). `external/Directory.Build.props` keeps Kitara's build settings off it. Only `Kitara.Tags` references it. |
| `tests/Kitara.Tags.AotCheck` | AOT test host: CI publishes it with Native AOT and checks that TagLib# opens an MP3 and a FLAC. |
| `third-party/` | Notices shipped with every build. |

## Planned stack

| Area | Choice |
|---|---|
| Language and runtime | C# on .NET 10 |
| User interface | Avalonia |
| Decoding and encoding | FFmpeg |
| Audio output | miniaudio |
| Tags | TagLib# |
| Library database | SQLite |
| Loudness / ReplayGain | libebur128 |

## Specification

Kitara is built from a clean-room behavior specification kept in a separate repository.
The implementation must follow the specs only; it must not
copy code, text, artwork or skins from any other product.

## License

GPL-3.0-only. See [LICENSE](LICENSE).

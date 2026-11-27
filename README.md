# Kitara

Kitara is a free, open-source music manager and player for Windows, macOS and Linux.
It aims to match the feature set of a full desktop music manager: playback of every common
audio format, a large tagged library, static and smart playlists, format conversion,
CD ripping and burning, and syncing to phones and other devices.

> Status: planning. No code yet.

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

Kitara is built from a clean-room behavior specification kept in a separate repository
(`musicbee-clone/docs/spec`). The implementation must follow the specs only; it must not
copy code, text, artwork or skins from any other product.

## License

GPL-3.0-only. See [LICENSE](LICENSE).

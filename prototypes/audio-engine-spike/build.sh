#!/usr/bin/env bash
# PROTOTYPE (audio engine spike). macOS / Linux: fetch miniaudio, build native wrapper + C# spike.
# Needs: clang or gcc, python3, dotnet 10 SDK, and FFmpeg 9.x shared libs
#   macOS: brew install ffmpeg   (check `ffmpeg -version` says 9.x; FFmpeg.AutoGen 9.0.1.1 needs libavcodec 63)
#   Linux: distro ffmpeg 9.x dev package, or a BtbN linux64-gpl-shared 9.1 build unpacked into deps/
set -euo pipefail
root="$(cd "$(dirname "$0")" && pwd)"
deps="$root/deps"; out="$root/out"
mkdir -p "$deps" "$out"
[ -f "$deps/miniaudio.h" ] || curl -sSL -o "$deps/miniaudio.h" https://raw.githubusercontent.com/mackron/miniaudio/0.11.26/miniaudio.h
python3 "$root/native/patch_miniaudio.py" "$deps/miniaudio.h" "$deps/miniaudio_patched.h"

case "$(uname -s)" in
  Darwin)
    cc -O2 -dynamiclib -fvisibility=hidden -I"$deps" "$root/native/kitara_audio.c" -o "$out/libkitara_audio.dylib" \
       -framework CoreFoundation -framework CoreAudio -framework AudioToolbox ;;
  Linux)
    cc -O2 -shared -fPIC -fvisibility=hidden -I"$deps" "$root/native/kitara_audio.c" -o "$out/libkitara_audio.so" -ldl -lpthread -lm ;;
esac

dotnet build "$root/Spike/Spike.csproj" -c Release -o "$out" --nologo -v q
echo "Built. Run: $out/Spike"

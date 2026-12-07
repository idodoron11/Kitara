#!/usr/bin/env bash
# Fetches Kitara's pinned FFmpeg for one RID: downloads the release archive named by
# external/ffmpeg/pin.json, checks its SHA-256 against the pin and unpacks it into the
# gitignored external/ffmpeg/dist/<rid>/. Used by CI and for local development alike.
#
#   build/fetch-ffmpeg.sh [rid]     (default: this machine's RID)
#
# Fails on a missing RID in the pin file or a hash mismatch. Does nothing when the
# pinned archive is already unpacked.
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
pin="$root/external/ffmpeg/pin.json"
repo="https://github.com/idodoron11/Kitara"

host_rid() {
  local os arch
  case "$(uname -s)" in
    MINGW*|MSYS*|CYGWIN*|Windows_NT) os=win ;;
    Darwin) os=osx ;;
    Linux) os=linux ;;
    *) echo "unknown OS: $(uname -s)" >&2; exit 1 ;;
  esac
  case "$(uname -m)" in
    x86_64|amd64) arch=x64 ;;
    arm64|aarch64) arch=arm64 ;;
    *) echo "unknown CPU: $(uname -m)" >&2; exit 1 ;;
  esac
  # Windows on Arm reports the emulated x64 shell; trust the OS instead.
  if [ "$os" = win ] && [ "${PROCESSOR_ARCHITECTURE:-}" = ARM64 -o "${PROCESSOR_ARCHITEW6432:-}" = ARM64 ]; then arch=arm64; fi
  echo "$os-$arch"
}

sha256() {
  if command -v sha256sum >/dev/null; then sha256sum "$1" | cut -d' ' -f1
  else shasum -a 256 "$1" | cut -d' ' -f1; fi
}

rid=${1:-$(host_rid)}
tag=$(sed -n 's/^ *"tag": *"\([^"]*\)".*/\1/p' "$pin")
want=$(sed -n "s/^ *\"$rid\": *\"\([0-9a-f]\{64\}\)\".*/\1/p" "$pin")
[ -n "$tag" ] || { echo "no tag in $pin" >&2; exit 1; }
[ -n "$want" ] || { echo "$pin has no SHA-256 for RID '$rid'" >&2; exit 1; }

dist="$root/external/ffmpeg/dist"
dest="$dist/$rid"
stamp="$dist/$rid.sha256"
if [ -d "$dest" ] && [ -f "$stamp" ] && [ "$(cat "$stamp")" = "$want" ]; then
  echo "Kitara FFmpeg $tag ($rid) is already in $dest"
  exit 0
fi

name="kitara-$tag-$rid.tar.gz"
mkdir -p "$dist"
archive="$dist/$name"
echo "Downloading $repo/releases/download/$tag/$name"
curl -fsSL --retry 5 --retry-all-errors -o "$archive" "$repo/releases/download/$tag/$name"
got=$(sha256 "$archive")
if [ "$got" != "$want" ]; then
  rm -f "$archive"
  echo "SHA-256 mismatch for $name: got $got, pinned $want" >&2
  exit 1
fi

rm -rf "$dest" "$stamp"
mkdir -p "$dest"
tar -xzf "$archive" -C "$dest"
rm -f "$archive"
echo "$want" > "$stamp"
echo "Kitara FFmpeg $tag ($rid) unpacked into $dest"

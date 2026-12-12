#!/usr/bin/env bash
# Packages a Native AOT publish of Kitara.App into the CI artefact layout.
#
#   build/package.sh <rid> <short-sha> <publish-dir> <out-dir>
#
# Windows: <out-dir>/kitara-<rid>-<sha>/ (a folder; upload-artifact zips it).
# macOS:   <out-dir>/kitara-<rid>-<sha>.tar.gz holding Kitara.app (minimal, unsigned).
# Linux:   <out-dir>/kitara-<rid>-<sha>.tar.gz holding kitara-<rid>-<sha>/.
# Each holds the app, Kitara's GPL-3.0 licence, Avalonia's NOTICE file
# (Ms-PL section 3(C): Ms-PL code inside a GPL-3.0 app) and TagLib#'s NOTICE file (LGPL-2.1,
# source in Kitara's fork), with licenses/ (FFmpeg's LGPL, its SOURCE.txt and libsoxr's licence,
# TagLib#'s LGPL-2.1, from the publish folder) beside them.
set -euo pipefail

rid=$1 sha=$2
publish=$(cd "$3" && pwd)
mkdir -p "$4"
out=$(cd "$4" && pwd)
root=$(cd "$(dirname "$0")/.." && pwd)
name="kitara-$rid-$sha"

stage="$out/$name"
rm -rf "$stage"
mkdir -p "$stage"

# Copy the published app without debug symbols.
copy_app() {
  local dest=$1
  mkdir -p "$dest"
  (cd "$publish" && find . -type f ! -name '*.pdb' ! -name '*.dbg' ! -path '*.dSYM/*' -print0 |
    while IFS= read -r -d '' f; do
      mkdir -p "$dest/$(dirname "$f")"
      cp -p "$f" "$dest/$f"
    done)
}

add_notices() {
  cp "$root/LICENSE" "$1/LICENSE"
  cp "$root/third-party/Avalonia-NOTICE.md" "$1/Avalonia-NOTICE.md"
  cp "$root/third-party/TagLibSharp-NOTICE.md" "$1/TagLibSharp-NOTICE.md"
  # Windows and Linux already have licenses/ here from copy_app; macOS has it in Contents/MacOS.
  if [ -d "$publish/licenses" ] && [ ! -d "$1/licenses" ]; then
    cp -R "$publish/licenses" "$1/licenses"
  fi
}

case "$rid" in
  win-*)
    copy_app "$stage"
    add_notices "$stage"
    echo "$stage"
    ;;
  osx-*)
    app="$stage/Kitara.app"
    copy_app "$app/Contents/MacOS"
    chmod +x "$app/Contents/MacOS/Kitara"
    cp "$root/build/macos/Info.plist" "$app/Contents/Info.plist"
    mkdir -p "$app/Contents/Resources"
    add_notices "$app/Contents/Resources"
    add_notices "$stage"
    tar -C "$stage" -czf "$out/$name.tar.gz" .
    echo "$out/$name.tar.gz"
    ;;
  linux-*)
    copy_app "$stage"
    chmod +x "$stage/Kitara"
    add_notices "$stage"
    tar -C "$out" -czf "$out/$name.tar.gz" "$name"
    echo "$out/$name.tar.gz"
    ;;
  *)
    echo "unknown RID: $rid" >&2
    exit 1
    ;;
esac

#!/usr/bin/env bash
# Builds Kitara's own audio-only FFmpeg for one RID, natively on that RID's machine.
#
#   external/ffmpeg/build.sh <rid> <out-dir>
#
# Produces <out-dir>/kitara-ffmpeg-<version>-k<n>-<rid>.tar.gz and its .sha256 file.
# The archive holds the FFmpeg shared libraries (named as FFmpeg.AutoGen loads them:
# avcodec-63.dll, libavcodec.so.63, libavcodec.63.dylib) and licenses/ with the
# FFmpeg and libsoxr licences and a SOURCE.txt pointing at the release that carries
# the exact source tarballs and this script.
#
# Needs: curl, tar with xz, make, a C compiler, cmake, and nasm on x64.
# Windows: run inside an MSYS2 CLANG64 (x64) or CLANGARM64 (arm64) shell.
# The release workflow is .github/workflows/ffmpeg.yml. Changing the configure flags or
# patches means bumping KITARA_BUILD, which makes a new release tag.
set -euo pipefail

FFMPEG_VERSION=9.1
FFMPEG_SHA256=1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433
FFMPEG_URL="https://ffmpeg.org/releases/ffmpeg-$FFMPEG_VERSION.tar.xz"
SOXR_VERSION=0.1.3
SOXR_SHA256=b111c15fdc8c029989330ff559184198c161100a59312f5dc19ddeb9b5a15889
SOXR_URL="https://sourceforge.net/projects/soxr/files/soxr-$SOXR_VERSION-Source.tar.xz/download"
KITARA_BUILD=2

TAG="ffmpeg-$FFMPEG_VERSION-k$KITARA_BUILD"
REPO_URL="https://github.com/idodoron11/Kitara"

# Milestone 01 scope: the PB-01 extensions of milestone 01 (ticket 06).
#   .mp3 .mp3pro .mp2 .mp1 .mpa .m2a .mla: mp3   .m4a .m4b (.m4p only to report it): mov
#   .aac: aac (ADTS)   .flac: flac   .ogg .oga .opus .spx: ogg   .webm .mka: matroska
#   .wv: wv   .tak: tak   .mpc .mp+ .mpp: mpc (SV7), mpc8 (SV8)   .ape: ape   .tta: tta
#   .ac3: ac3   .adx: adx   .wav .bwf: wav   .aif .aiff: aiff   .wma: asf
DEMUXERS=aac,ac3,adx,aiff,ape,asf,flac,matroska,mov,mp3,mpc,mpc8,ogg,tak,tta,wav,wv
PARSERS=aac,ac3,adx,flac,mpegaudio,opus,tak,vorbis
DECODERS=aac,aac_fixed,alac,ac3,ac3_fixed,eac3,adpcm_adx,adpcm_ms,adpcm_ima_wav,ape,flac
DECODERS+=,mp1,mp1float,mp2,mp2float,mp3,mp3float,mpc7,mpc8,opus,speex,tak,tta,vorbis,wavpack
DECODERS+=,wmav1,wmav2,wmapro,wmalossless
DECODERS+=,pcm_s16le,pcm_s16be,pcm_s24le,pcm_s24be,pcm_s32le,pcm_s32be
DECODERS+=,pcm_f32le,pcm_f32be,pcm_f64le,pcm_f64be,pcm_u8,pcm_s8,pcm_alaw,pcm_mulaw
# FFmpeg's own encoders and muxers, so the tests generate their media with this build
# (and later milestones convert with it). Formats with no native encoder here (MP3, MP1,
# Speex, TAK, APE, Musepack) come from the tests' committed media instead.
ENCODERS=flac,pcm_s16le,pcm_s16be,aac,opus,vorbis,mp2,ac3,wavpack,tta,adpcm_adx,wmav2
MUXERS=flac,wav,aiff,mov,ipod,adts,ogg,matroska,webm,mp2,ac3,wv,tta,adx,asf

usage() { echo "usage: $0 <rid> <out-dir> | --tag | --fetch-sources <dir>" >&2; exit 2; }

sha256() {
  if command -v sha256sum >/dev/null; then sha256sum "$1" | cut -d' ' -f1
  else shasum -a 256 "$1" | cut -d' ' -f1; fi
}

fetch() { # url file sha256 (into $src)
  local file="$src/$2"
  if [ ! -f "$file" ] || [ "$(sha256 "$file")" != "$3" ]; then
    curl -fsSL --retry 5 --retry-all-errors -o "$file.part" "$1"
    mv "$file.part" "$file"
  fi
  local got
  got=$(sha256 "$file")
  if [ "$got" != "$3" ]; then echo "SHA-256 mismatch for $2: got $got, want $3" >&2; exit 1; fi
}

fetch_sources() {
  fetch "$FFMPEG_URL" "ffmpeg-$FFMPEG_VERSION.tar.xz" "$FFMPEG_SHA256"
  fetch "$SOXR_URL" "soxr-$SOXR_VERSION-Source.tar.xz" "$SOXR_SHA256"
}

here=$(cd "$(dirname "$0")" && pwd)
case "${1:-}" in
  --tag) echo "$TAG"; exit 0 ;;
  --fetch-sources) [ $# -eq 2 ] || usage; mkdir -p "$2"; src=$(cd "$2" && pwd); fetch_sources; exit 0 ;;
esac
[ $# -eq 2 ] || usage

rid=$1
mkdir -p "$2"
out=$(cd "$2" && pwd)
work="$here/work/$rid"
src="$here/work/src"
mkdir -p "$work" "$src"
fetch_sources

case "$rid" in
  win-*) os=windows ;;
  osx-*) os=macos; export MACOSX_DEPLOYMENT_TARGET=13.0 ;;
  linux-*) os=linux ;;
  *) echo "unknown RID: $rid" >&2; exit 2 ;;
esac
jobs=$(getconf _NPROCESSORS_ONLN 2>/dev/null || sysctl -n hw.ncpu 2>/dev/null || echo 4)

# Tools. Windows (MSYS2 CLANG*): LLVM's binutils, Ninja for CMake, and native paths for
# the compiler (it is not an MSYS program).
native_path() { if [ "$os" = windows ]; then cygpath -m "$1"; else echo "$1"; fi; }
first_tool() {
  local t
  for t in "$@"; do command -v "$t" >/dev/null && { echo "$t"; return; }; done
  echo "none of: $*" >&2; exit 1
}
cmake_gen=()
if [ "$os" = windows ]; then
  cmake_gen=(-G Ninja)
  OBJDUMP=$(first_tool llvm-objdump objdump)
  STRIP=$(first_tool llvm-strip strip)
fi

# libsoxr, static and position-independent, linked into swresample. A separate soxr
# library would not be found next to swresample by Windows' loader.
rm -rf "$work/soxr-src" "$work/soxr-build" "$work/soxr"
mkdir -p "$work/soxr-src"
tar -xJf "$src/soxr-$SOXR_VERSION-Source.tar.xz" -C "$work/soxr-src" --strip-components=1 \
  --exclude='*/inst-check-soxr-lsr'
cmake -S "$work/soxr-src" -B "$work/soxr-build" ${cmake_gen[@]+"${cmake_gen[@]}"} \
  -DCMAKE_POLICY_VERSION_MINIMUM=3.5 -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_INSTALL_PREFIX="$work/soxr" -DCMAKE_POSITION_INDEPENDENT_CODE=ON \
  -DBUILD_SHARED_LIBS=OFF -DBUILD_TESTS=OFF -DBUILD_EXAMPLES=OFF \
  -DWITH_OPENMP=OFF -DWITH_LSR_BINDINGS=OFF -DWITH_DEV_TRACE=OFF
cmake --build "$work/soxr-build" -j "$jobs"
cmake --install "$work/soxr-build"
soxr_lib="$work/soxr/lib"
[ -d "$soxr_lib" ] || soxr_lib="$work/soxr/lib64"
soxr_inc=$(native_path "$work/soxr/include")
soxr_lib=$(native_path "$soxr_lib")

# FFmpeg: audio only. --disable-everything and --disable-autodetect, then only the
# components above, so no programs, no video, no network and no system libraries.
rm -rf "$work/ffmpeg-src" "$work/ffmpeg"
mkdir -p "$work/ffmpeg-src"
tar -xJf "$src/ffmpeg-$FFMPEG_VERSION.tar.xz" -C "$work/ffmpeg-src" --strip-components=1

flags=(
  --prefix="$work/ffmpeg"
  --extra-version="k$KITARA_BUILD"
  --disable-everything --disable-autodetect
  --disable-programs --disable-doc --disable-network
  --disable-avdevice --disable-avfilter --disable-swscale
  --disable-static --enable-shared --disable-debug
  --enable-avcodec --enable-avformat --enable-swresample --enable-libsoxr
  --enable-protocol=file
  --enable-demuxer="$DEMUXERS"
  --enable-parser="$PARSERS"
  --enable-decoder="$DECODERS"
  --enable-encoder="$ENCODERS"
  --enable-muxer="$MUXERS"
  --extra-cflags="-I$soxr_inc"
  --extra-ldflags="-L$soxr_lib"
  --extra-libs="-lm"
)
case "$os" in
  windows) flags+=(--cc=clang --target-os=mingw32 --enable-w32threads) ;;
  macos) flags+=(--cc=clang --enable-pthreads --install-name-dir=@loader_path) ;;
  linux) flags+=(--enable-pthreads) ;;
esac
case "$rid" in *-x64) command -v nasm >/dev/null || { echo "nasm is required on x64" >&2; exit 1; } ;; esac

(cd "$work/ffmpeg-src" && ./configure "${flags[@]}" || { tail -50 ffbuild/config.log; exit 1; })

# The configuration must be exactly the listed audio components plus libsoxr.
upper() { echo "$1" | tr '[:lower:]' '[:upper:]'; }
check_kind() { # kind comma-list
  local cfg="$work/ffmpeg-src/config_components.h" kind=$1 list=$2 bad=0 want got n K
  K=$(upper "$kind")
  n=$(echo "$list" | tr ',' '\n' | wc -l | tr -d ' ')
  for want in ${list//,/ }; do
    grep -q "^#define CONFIG_$(upper "$want")_$K 1$" "$cfg" || { echo "not enabled: $kind $want" >&2; bad=1; }
  done
  got=$(grep -c "^#define CONFIG_[A-Z0-9_]*_$K 1$" "$cfg" || true)
  echo "${kind}s enabled: $got (listed: $n)"
  [ "$got" = "$n" ] || { echo "${kind}s: $got enabled, $n listed" >&2; bad=1; }
  return $bad
}
check_config() {
  local h="$work/ffmpeg-src/config.h" bad=0 want
  check_kind demuxer "$DEMUXERS" || bad=1
  check_kind parser "$PARSERS" || bad=1
  check_kind decoder "$DECODERS" || bad=1
  check_kind encoder "$ENCODERS" || bad=1
  check_kind muxer "$MUXERS" || bad=1
  check_kind protocol file || bad=1
  grep "^#define CONFIG_[A-Z0-9_]*_BSF 1$" "$work/ffmpeg-src/config_components.h" || true  # selected by demuxers
  for want in filter; do
    if grep -q "^#define CONFIG_[A-Z0-9_]*_$(upper $want) 1$" "$work/ffmpeg-src/config_components.h"; then
      echo "unexpected ${want}s enabled:" >&2
      grep "^#define CONFIG_[A-Z0-9_]*_$(upper $want) 1$" "$work/ffmpeg-src/config_components.h" >&2
      bad=1
    fi
  done
  for want in "CONFIG_LIBSOXR 1" "CONFIG_SWRESAMPLE 1" "CONFIG_SWSCALE 0" "CONFIG_AVFILTER 0" \
              "CONFIG_AVDEVICE 0" "CONFIG_NETWORK 0" "CONFIG_FFMPEG 0" "CONFIG_FFPROBE 0" "CONFIG_GPL 0"; do
    grep -q "^#define $want$" "$h" || { echo "config.h lacks: #define $want" >&2; bad=1; }
  done
  return $bad
}
check_config

make -C "$work/ffmpeg-src" -j "$jobs"
make -C "$work/ffmpeg-src" install

# Stage: the real library files under the names the loader asks for, no symlinks.
name="kitara-$TAG-$rid"
stage="$work/$name"
rm -rf "$stage"
mkdir -p "$stage/licenses/FFmpeg" "$stage/licenses/libsoxr"
libs=(avutil avcodec avformat swresample)
for lib in "${libs[@]}"; do
  case "$os" in
    windows) f=$(cd "$work/ffmpeg/bin" && ls "$lib"-[0-9]*.dll); cp "$work/ffmpeg/bin/$f" "$stage/$f" ;;
    macos) f=$(cd "$work/ffmpeg/lib" && ls "lib$lib".[0-9]*.dylib | awk 'length < min || !min { min=length; s=$0 } END { print s }')
           cp -L "$work/ffmpeg/lib/$f" "$stage/$f" ;;
    linux) f=$(readelf -d "$work/ffmpeg/lib/lib$lib.so" | sed -n 's/.*(SONAME).*\[\(.*\)\]/\1/p')
           cp -L "$work/ffmpeg/lib/lib$lib.so" "$stage/$f" ;;
  esac
done
case "$os" in
  windows) "$STRIP" --strip-unneeded "$stage"/*.dll ;;
  macos) strip -x "$stage"/*.dylib ;;
  linux) strip --strip-unneeded "$stage"/*.so.* ;;
esac

# Every library may depend only on the OS and on the other libraries in the archive.
check_deps() {
  local bad=0 f dep
  for f in "$stage"/*.*; do
    [ -f "$f" ] || continue
    case "$os" in
      windows) deps=$("$OBJDUMP" -p "$f" | sed -n 's/^[[:space:]]*DLL Name: //p') ;;
      macos) deps=$(otool -L "$f" | tail -n +2 | awk '{print $1}') ;;
      linux) deps=$(readelf -d "$f" | sed -n 's/.*(NEEDED).*\[\(.*\)\]/\1/p') ;;
    esac
    echo "$(basename "$f"): $(echo $deps)"
    for dep in $deps; do
      case "$os:$dep" in
        windows:avutil-*|windows:avcodec-*|windows:avformat-*|windows:swresample-*) ;;
        windows:api-ms-win-*|windows:KERNEL32.dll|windows:kernel32.dll|windows:USER32.dll|windows:ADVAPI32.dll|windows:bcrypt.dll|windows:ole32.dll|windows:SHELL32.dll|windows:ucrtbase.dll) ;;
        macos:@loader_path/*|macos:/usr/lib/libSystem.B.dylib|macos:/System/Library/Frameworks/*) ;;
        linux:libavutil.so.*|linux:libavcodec.so.*|linux:libavformat.so.*|linux:libswresample.so.*) ;;
        linux:libc.so.6|linux:libm.so.6|linux:libpthread.so.0|linux:libdl.so.2|linux:ld-linux-*) ;;
        *) echo "  not allowed: $dep" >&2; bad=1 ;;
      esac
    done
  done
  return $bad
}
check_deps

cp "$work/ffmpeg-src/COPYING.LGPLv2.1" "$work/ffmpeg-src/LICENSE.md" "$stage/licenses/FFmpeg/"
cp "$work/soxr-src/COPYING.LGPL" "$work/soxr-src/LICENCE" "$stage/licenses/libsoxr/"
configuration=$(sed -n 's/^#define FFMPEG_CONFIGURATION "\(.*\)"$/\1/p' "$work/ffmpeg-src/config.h")
cat > "$stage/licenses/FFmpeg/SOURCE.txt" <<EOF
Kitara ships FFmpeg $FFMPEG_VERSION (https://ffmpeg.org), licensed under the GNU LGPL
version 2.1 or later (COPYING.LGPLv2.1, LICENSE.md), with libsoxr $SOXR_VERSION
(https://sourceforge.net/projects/soxr/) statically linked into libswresample, licensed
under the GNU LGPL version 2.1 or later (../libsoxr/).

The exact source code of both, and the script that built these libraries, are published
with Kitara's FFmpeg release $TAG:

  $REPO_URL/releases/tag/$TAG

Files: ffmpeg-$FFMPEG_VERSION.tar.xz (SHA-256 $FFMPEG_SHA256),
       soxr-$SOXR_VERSION-Source.tar.xz (SHA-256 $SOXR_SHA256),
       build.sh. No patches are applied.

RID: $rid
Configuration: $configuration
EOF

archive="$out/$name.tar.gz"
tar -C "$stage" -czf "$archive" .
echo "$(sha256 "$archive")  $name.tar.gz" > "$archive.sha256"
cat "$archive.sha256"

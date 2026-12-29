#!/usr/bin/env bash
# Re-creates the committed test media (see ORIGIN.txt): the tone WAVs from make-tone.py,
# encoded with Ubuntu 24.04's packaged encoders inside a throwaway container.
#   tests/Kitara.Audio.Tests/Media/Committed/make-media.sh   (needs python3 and docker)
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
python3 -I "$here/make-tone.py" "$work"
docker run --rm -v "$work:/w" ubuntu:24.04 bash -c '
  set -e
  sed -i "s/Components: main restricted/Components: main restricted universe multiverse/" /etc/apt/sources.list.d/ubuntu.sources
  apt-get update -qq >/dev/null
  DEBIAN_FRONTEND=noninteractive apt-get install -y -qq lame speex musepack-tools >/dev/null
  cd /w
  dpkg-query -W lame speex musepack-tools
  lame --quiet -b 128 tone-44k1.wav tone.mp3
  lame --quiet -b 320 --nores split.wav split.mp3
  speexenc -u tone-32k.wav tone.spx
  mpcenc --silent --standard tone-44k1.wav tone.mpc'
python3 -I "$here/split-mp3.py" "$work/split.mp3" 66444 "$work/split-1.mp3" "$work/split-2.mp3"
cp "$work/split-1.mp3" "$work/split-2.mp3" "$here/"
cp "$work/tone.mp3" "$work/tone.spx" "$work/tone.mpc" "$here/"
rm -rf "$work"

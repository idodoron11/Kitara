"""Cuts an MP3 that LAME made into two that play on without a break, at a sample and not at a frame:
each gets a LAME tag that says how much of its first and last frames to leave out. So the frames around
the cut are what LAME made of the unbroken tone, and what is heard there is the player's doing. (Two
separate runs of LAME take what is beyond their edges for silence, which no player can put right.)
The input needs LAME's --nores: a frame must not use bits of the one before.

  python3 -I split-mp3.py split.mp3 66444 split-1.mp3 split-2.mp3"""
import struct, sys

SPF, DECODER_DELAY = 1152, 529  # samples in a frame; what a decoder adds to the encoder's delay
TAG = 4 + 32                    # the Info tag's place in its frame: after the header and stereo side info
LAME = TAG + 120

def frames_of(data):
    at, frames = 0, []
    while at + 4 <= len(data) and data[at] == 0xFF:
        kbps = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320][data[at + 2] >> 4]
        size = 144 * kbps * 1000 // 44100 + (data[at + 2] >> 1 & 1)
        frames.append(data[at:at + size])
        at += size
    return frames

def crc16(data):
    crc = 0
    for byte in data:
        crc ^= byte
        for _ in range(8): crc = crc >> 1 ^ (0xA001 if crc & 1 else 0)
    return crc

def write(path, tag, audio, delay, padding):
    music, tag = b''.join(audio), bytearray(tag)
    struct.pack_into('>II', tag, TAG + 8, len(audio), len(tag) + len(music))
    tag[LAME + 21:LAME + 24] = (delay << 12 | padding).to_bytes(3, 'big')
    struct.pack_into('>IH', tag, LAME + 28, len(tag) + len(music), crc16(music))
    struct.pack_into('>H', tag, 190, crc16(tag[:190]))
    open(path, 'wb').write(tag + music)

source, cut, first, second = sys.argv[1], int(sys.argv[2]), sys.argv[3], sys.argv[4]
tag, *audio = frames_of(open(source, 'rb').read())
assert tag[TAG:TAG + 4] in (b'Info', b'Xing') and tag[LAME:LAME + 4] == b'LAME'
gaps = int.from_bytes(tag[LAME + 21:LAME + 24], 'big')
delay, padding = gaps >> 12, gaps & 0xFFF
at = cut + delay + DECODER_DELAY       # the cut, in what a decoder makes of all frames
last = at // SPF                       # the frame it is in
write(first, tag, audio[:last + 1], delay, (last + 1) * SPF - at + DECODER_DELAY)
start = last - 1                       # one frame more, which the decoder needs to begin well
write(second, tag, audio[start:], at - start * SPF - DECODER_DELAY, padding)

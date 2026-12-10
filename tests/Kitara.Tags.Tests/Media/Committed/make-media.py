"""Writes the committed Tags test media (see ORIGIN.txt) byte by byte.

Usage: python make-media.py <tone.mp3> <output folder>

<tone.mp3> is the committed Audio test tone (tests/Kitara.Audio.Tests/Media/Committed/tone.mp3).
Every tag and container byte is laid out here by hand, from the ID3v2.2, ID3v2.3 and RIFF
specifications, so the files do not depend on TagLib# (the reader under test). The output is
deterministic: running the script again gives the same bytes.
"""
import math
import struct
import sys

MP3_FRAMES = 60  # about 25 KB of 128 kbit/s audio (1.57 s): over the 20 KB scan threshold


def mp3_frames(tone, count):
    """The first `count` MPEG frames of the tone after its LAME Info frame (so no stale frame count)."""
    frames = []
    pos = 0
    while pos + 4 <= len(tone) and len(frames) <= count:
        b1, b2 = tone[pos + 1], tone[pos + 2]
        if tone[pos] != 0xFF or (b1 & 0xE0) != 0xE0:
            raise ValueError(f"no MPEG frame sync at {pos}")
        bitrate = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320][b2 >> 4] * 1000
        rate = [44100, 48000, 32000][(b2 >> 2) & 3]
        size = 144 * bitrate // rate + ((b2 >> 1) & 1)
        frames.append(tone[pos:pos + size])
        pos += size
    return b"".join(frames[1:count + 1])  # frame 0 is the Info frame


def syncsafe(n):
    return bytes([(n >> 21) & 0x7F, (n >> 14) & 0x7F, (n >> 7) & 0x7F, n & 0x7F])


def latin1(text):
    return b"\x00" + text.encode("latin-1")


def utf16(text):
    return b"\x01" + b"\xff\xfe" + text.encode("utf-16-le")


# ID3v2.2: 3-byte frame ids, 3-byte big-endian sizes, no flags.
def v22_frame(fid, body):
    return fid.encode("ascii") + struct.pack(">I", len(body))[1:] + body


def v22_tag(frames, padding=64):
    body = b"".join(frames) + b"\x00" * padding
    return b"ID3\x02\x00\x00" + syncsafe(len(body)) + body


# ID3v2.3: 4-byte ids, 4-byte big-endian sizes, 2 flag bytes.
def v23_frame(fid, body, size=None):
    return fid.encode("ascii") + struct.pack(">I", len(body) if size is None else size) + b"\x00\x00" + body


def v23_tag(frames, padding=64):
    body = b"".join(frames) + b"\x00" * padding
    return b"ID3\x03\x00\x00" + syncsafe(len(body)) + body


def chunk(cid, body):
    data = cid.encode("ascii") + struct.pack("<I", len(body)) + body
    return data + (b"\x00" if len(body) % 2 else b"")


def info_value(text):
    return text.encode("utf-8") + b"\x00"


def tone_pcm(rate, frames, amp=0.4):
    """The Kitara test tone (440 Hz left, 660 Hz right), 16-bit stereo, as make-tone.py writes it."""
    data = bytearray()
    for i in range(frames):
        t = i / rate
        data += struct.pack("<hh", round(amp * 32767 * math.sin(2 * math.pi * 440 * t)),
                            round(amp * 32767 * math.sin(2 * math.pi * 660 * t)))
    return bytes(data)


def id3v22_mp3(audio):
    tag = v22_tag([
        v22_frame("TT2", latin1("Two Point Two")),
        v22_frame("TP1", latin1("Old Tagger")),
        v22_frame("TAL", latin1("Three-Letter Frames")),
        v22_frame("TYE", latin1("1998")),
        v22_frame("TRK", latin1("4/9")),
        v22_frame("TCO", latin1("Jazz")),
        v22_frame("TCM", latin1("A Composer")),
        v22_frame("TXT", latin1("A Lyricist")),
        v22_frame("TOA", latin1("The Original Artist")),
        v22_frame("COM", b"\x00eng\x00" + b"Written as ID3v2.2"),
        # A user text frame in UTF-16: description "MOOD", NUL terminator, then the value with its own BOM.
        v22_frame("TXX", utf16("MOOD") + b"\x00\x00" + b"\xff\xfe" + "Mellow".encode("utf-16-le")),
    ])
    return tag + audio


def damaged_mp3(audio):
    # A good TIT2 and TPE1, then a TALB frame whose size (0x7FFF) runs far past the end of the tag.
    frames = [
        v23_frame("TIT2", latin1("Survivor")),
        v23_frame("TPE1", latin1("Damaged Tagger")),
        v23_frame("TALB", latin1("Lost Album"), size=0x7FFF),
    ]
    return v23_tag(frames, padding=16) + audio


def info_id3_wav():
    rate, frames = 8000, 6000  # 0.75 s, 24,000 bytes of PCM
    fmt = struct.pack("<HHIIHH", 1, 2, rate, rate * 4, 4, 16)
    info = b"INFO" + b"".join([
        chunk("INAM", info_value("Info Title")),
        chunk("IART", info_value("Info Artist")),
        chunk("IPRD", info_value("Info Album")),
        chunk("IGNR", info_value("Info Genre")),
        chunk("ICMT", info_value("Only in INFO")),
        chunk("IMUS", info_value("Info Composer")),
        chunk("IWRI", info_value("Info Lyricist")),
        chunk("iaar", info_value("Info Album Artist")),
        chunk("itrk", info_value("3")),
        chunk("ICRD", info_value("2004")),
        chunk("ISFT", info_value("make-media.py")),
    ])
    id3 = v23_tag([
        v23_frame("TIT2", latin1("ID3 Title")),
        v23_frame("TPE1", latin1("ID3 Artist")),
        v23_frame("TCON", latin1("ID3 Genre")),
    ], padding=0)
    body = b"WAVE" + chunk("fmt ", fmt) + chunk("data", tone_pcm(rate, frames)) + chunk("LIST", info) + chunk("ID3 ", id3)
    return b"RIFF" + struct.pack("<I", len(body)) + body


def main():
    tone_path, out = sys.argv[1], sys.argv[2]
    audio = mp3_frames(open(tone_path, "rb").read(), MP3_FRAMES)
    for name, data in [
        ("id3v22.mp3", id3v22_mp3(audio)),
        ("damaged-id3v2.mp3", damaged_mp3(audio)),
        ("info-id3.wav", info_id3_wav()),
    ]:
        with open(f"{out}/{name}", "wb") as f:
            f.write(data)
        print(name, len(data))


if __name__ == "__main__":
    main()

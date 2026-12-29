import math, struct, sys
def write(path, rate, frames, amp=0.4):
    data = bytearray()
    for i in range(frames):
        t = i / rate
        l = round(amp * 32767 * math.sin(2*math.pi*440*t)); r = round(amp * 32767 * math.sin(2*math.pi*660*t))
        data += struct.pack('<hh', l, r)
    hdr = b'RIFF' + struct.pack('<I', 36+len(data)) + b'WAVEfmt ' + struct.pack('<IHHIIHH', 16, 1, 2, rate, rate*4, 4, 16) + b'data' + struct.pack('<I', len(data))
    open(path, 'wb').write(hdr + data)
out = sys.argv[1]
write(out + '/tone-44k1.wav', 44100, 132300)
write(out + '/tone-32k.wav', 32000, 96000)
write(out + '/split.wav', 44100, 132888)

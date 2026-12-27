"""Lays out KONTRON / PV images by hand, and prints what each holds by construction.

  python3 make_fixtures.py <folder> > spec-expected.tsv

Columns: file, frames, width, height, colour table (yes/no), SHA-256 of all images' samples,
SHA-256 of the colour table or "-".
"""
import hashlib
import struct

import sys

out = sys.argv[1] if len(sys.argv) > 1 else "."
MAGIC = bytes([0x01, 0x00, 0x47, 0x12, 0x6D, 0xB0])


def sha(data):
    return hashlib.sha256(data).hexdigest()


def save(name, w, h, frames, palette, reserved=None, trailing=b""):
    if reserved is None:
        reserved = bytearray(118)
    samples = bytes((i * 37 + 11 + i // (w * h)) % 256 for i in range(w * h * frames))
    data = MAGIC + struct.pack("<HH", w, h) + bytes(reserved) + (palette or b"") + samples + trailing
    open(f"{out}/{name}", "wb").write(data)
    print(f"{name}\t{frames}\t{w}\t{h}\t{'yes' if palette else 'no'}\t{sha(samples)}\t{sha(palette) if palette else '-'}")


palette = bytes((i * 3 + c * 85) % 256 for i in range(256) for c in range(3))
# As GrafX2's Save_IMG lays a file out: FF at header byte 14, signature length at 32, the text from 33.
grafx2 = bytearray(118)
grafx2[4] = 0xFF
grafx2[22] = 64
text = b"GRAFX2 by SunsetDesign (IMG format taken from PV (c)W.Wiedmann)"
grafx2[23:23 + 64] = text + b"\0"  # 63 characters and the NUL memcpy takes along
save("grafx2.img", 13, 7, 1, palette, grafx2)
save("palette-trailing.img", 9, 5, 1, palette, trailing=b"\x01\x02\x03")
save("kontron.img", 13, 7, 1, None)
save("kontron-three.img", 11, 6, 3, None)

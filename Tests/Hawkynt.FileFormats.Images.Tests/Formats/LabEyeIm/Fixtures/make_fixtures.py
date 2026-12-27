"""Makes the IM fixtures: Pillow writes what it can, the rest is laid out by hand as Pillow's reader expects.

Run with a Pillow below 15 (IM is deprecated in 13 and goes in 15):  python3 make_fixtures.py <folder>
"""
import struct
import sys
import warnings

from PIL import Image

warnings.simplefilter("ignore")
out = sys.argv[1] if len(sys.argv) > 1 else "."
W, H = 7, 5


def samples(count, step, offset=0):
    return bytes((i * step + offset) & 0xFF for i in range(count))


def header(lines, lut=None):
    text = "".join(f"{line}\r\n" for line in lines).encode("ascii")
    return text + b"\0" * (511 - len(text)) + b"\x1a" + (lut or b"")


def save(name, data):
    with open(f"{out}/{name}", "wb") as f:
        f.write(data)


def size(w=W, h=H):
    return f"Image size (x*y): {w}*{h}"


# What Pillow writes itself.
Image.frombytes("L", (W, H), samples(W * H, 7)).save(f"{out}/pil-l.im")
Image.frombytes("1", (W, H), samples(H, 37)).save(f"{out}/pil-1.im")
p = Image.frombytes("P", (W, H), samples(W * H, 3))
p.putpalette(samples(3 * 16, 29, 5))
p.save(f"{out}/pil-p.im")
Image.frombytes("LA", (W, H), samples(W * H * 2, 11)).save(f"{out}/pil-la.im")
pa = Image.frombytes("PA", (W, H), samples(W * H * 2, 5))
pa.putpalette(samples(3 * 256, 13, 1))
pa.save(f"{out}/pil-pa.im")
Image.frombytes("RGB", (W, H), samples(W * H * 3, 13)).save(f"{out}/pil-rgb.im")
Image.frombytes("RGBA", (W, H), samples(W * H * 4, 17)).save(f"{out}/pil-rgba.im")
Image.frombytes("RGBX", (W, H), samples(W * H * 4, 19)).save(f"{out}/pil-rgbx.im")
Image.frombytes("CMYK", (W, H), samples(W * H * 4, 23)).save(f"{out}/pil-cmyk.im")
Image.frombytes("YCbCr", (W, H), samples(W * H * 3, 31)).save(f"{out}/pil-ycc.im")
Image.frombytes("I", (W, H), struct.pack(f"<{W * H}i", *[i * 1234567 - 20000000 for i in range(W * H)])).save(f"{out}/pil-i.im")
Image.frombytes("I;16", (W, H), struct.pack(f"<{W * H}H", *[i * 1873 for i in range(W * H)])).save(f"{out}/pil-i16.im")
Image.frombytes("F", (W, H), struct.pack(f"<{W * H}f", *[i * 0.75 - 9.5 for i in range(W * H)])).save(f"{out}/pil-f.im")

# Laid out by hand.
n = W * H
grey_lut = bytes(255 - i for i in range(256)) * 3
save("grey-lut.im", header(["Image type: Greyscale image", size(), "Lut: 1"], grey_lut) + samples(n, 7))
save("rgb-lut.im", header(["Image type: RGB image", size(), "Lut: 1"], grey_lut) + samples(n * 3, 13))
save("x24.im", header(["Image type: X 24 image", size()]) + samples(n * 3, 41))
save("rgb3.im", header(["Image type: RGB3 image", size()]) + samples(n * 3, 43))
save("b2.im", header(["Image type: B2 image", size()]) + samples(2 * H, 57))
save("b4.im", header(["Image type: B4 image", size(), "Lut: 1"], samples(256, 71, 3) + samples(256, 29, 100) + samples(256, 13, 200)) + samples(4 * H, 59))
save("l8s.im", header(["Image type: L 8S image", size()]) + samples(n, 61))
save("l16s.im", header(["Image type: L*16S image", size()]) + samples(n * 2, 67))
save("l16b.im", header(["Image type: L 16B image", size()]) + samples(n * 2, 73))
save("l32-s.im", header(["Image type: L 32 S image", size()]) + samples(n * 4, 79))
save("l32-f.im", header(["Image type: L 32 F image", size()]) + samples(n * 4, 83))
save("l12.im", header(["Image type: L*12 image", size()]) + samples(((W * 12 + 7) // 8) * H, 89))
save("l5.im", header(["Image type: L*5 image", size(), "Comment: five bits", "Comment: bottom row first"]) + samples(((W * 5 + 7) // 8) * H, 97))
save("frames.im", header(["Image type: Greyscale image", "Name: frames.im", size(), "File size (no of images): 3",
                          "Date: 1994-05-06", "Scale (x,y): 2,3", "Digitalization equipment: none"]) + samples(n * 3, 101))
save("frames-rgb.im", header(["Image type: RGB image", size(), "File size (no of images): 2"]) + samples(n * 6, 103))
# A header that ends with the 0x1A right after LF lines, no padding at all.
save("short-header.im", b"Image type: Greyscale image\nImage size (x*y): 7*5\n\x1a" + samples(n, 107))

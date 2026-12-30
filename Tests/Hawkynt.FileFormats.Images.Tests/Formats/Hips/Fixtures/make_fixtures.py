"""Lays out HIPS-1 and HIPS-2 sequences by hand, and prints what each holds by construction.

  python3 make_fixtures.py <folder> > spec-expected.tsv

Columns: file, frames, width, height, SHA-256 of every pixel's number as a little-endian double (complex: magnitude),
or of the RGB bytes for the colour formats.
"""
import hashlib
import math
import struct
import sys

out = sys.argv[1] if len(sys.argv) > 1 else "."
W, H = 7, 5
N = W * H


def hips1(frames, fmt, bits, packing, history="\n", description="", sep="\n"):
    head = f"maker\nseq\n{frames}\n1994-05-06\n{H}{sep}{W}{sep}{bits}{sep}{packing}{sep}{fmt}\n"
    return (head + history + description + ".\n").encode("latin-1")


def hips2(frames, fmt, params=(), history="made by hand\n", description="a test\n", colors=1):
    lines = ["HIPS", "maker", "seq", str(frames), "1994-05-06", str(H), str(W), str(H - 1), str(W - 2), "1", "2", str(fmt), str(colors)]
    text = "".join(line + "\n" for line in lines)
    text += f"{len(history)}\n{history}{len(description)}\n{description}{len(params)}\n"
    binary = b""
    for name, kind, values in params:
        if len(values) == 1:
            text += f"{name} {kind} 1 {values[0]}\n"
        else:
            text += f"{name} {kind} {len(values)} {len(binary)}\n"
            packed = {"c": lambda v: bytes(v), "b": lambda v: bytes(v), "s": lambda v: struct.pack(f"<{len(v)}h", *v),
                      "i": lambda v: struct.pack(f"<{len(v)}i", *v), "f": lambda v: struct.pack(f"<{len(v)}f", *v)}[kind](values)
            binary += packed + b"\0" * (-len(packed) % 4)
    size = f"{len(binary)}\n"
    text += " " * (-(len(text) + len(size)) % 4) + size
    return text.encode("latin-1") + binary


def save(name, header, data, numbers=None, rgb=None, frames=1):
    with open(f"{out}/{name}", "wb") as f:
        f.write(header + data)
    digest = hashlib.sha256(rgb if rgb is not None else struct.pack(f"<{len(numbers)}d", *numbers)).hexdigest()
    print(f"{name}\t{frames}\t{W}\t{H}\t{digest}")


def ramp(count, step, offset=0, mod=256):
    return [(i * step + offset) % mod for i in range(count)]


b = ramp(N * 3, 7)
save("byte.hips", hips1(3, 0, 8, 0, "made|\\\nby hand\n", "three frames\nof bytes\n"), bytes(b), b, frames=3)
save("byte-one.hips", hips1(1, 0, 8, 0), bytes(ramp(N, 3, 1)), ramp(N, 3, 1))
s = [v - 30000 for v in ramp(N * 2, 1777, 0, 60000)]
save("short.hips", hips1(2, 1, 16, 0), struct.pack(f"<{len(s)}h", *s), s, frames=2)
i = [v * 9973 - 2000000 for v in range(N)]
save("int.hips", hips1(1, 2, 32, 0), struct.pack(f"<{N}i", *i), i)
f = [v * 0.25 - 3.5 for v in range(N)]
save("float.hips", hips1(1, 3, 32, 0), struct.pack(f"<{N}f", *f), f)
save("float-big.hips", hips1(1, 3, 32, 0), struct.pack(f">{N}f", *[v + 1000.5 for v in f]), [v + 1000.5 for v in f])
c = [(v * 0.5, 2.0 - v) for v in range(N)]
save("complex.hips", hips1(1, 4, 64, 0), b"".join(struct.pack("<ff", *p) for p in c), [math.hypot(*map(lambda x: struct.unpack("<f", struct.pack("<f", x))[0], p)) for p in c])
rows = (W + 7) // 8
packed = bytes(ramp(rows * H, 0x5B, 0x33))
bits = [((packed[y * rows + x // 8] >> (7 - x % 8)) & 1) * 255 for y in range(H) for x in range(W)]
save("packed.hips", hips1(1, 0, 1, 1), packed, bits)
lsb = [((packed[y * rows + x // 8] >> (x % 8)) & 1) * 255 for y in range(H) for x in range(W)]
save("packed-lsb.hips", hips1(1, 0, 1, 2), packed, lsb)
save("one-line.hips", hips1(1, 0, 8, 0, sep=" "), bytes(ramp(N, 11)), ramp(N, 11))

params = [("ratio", "f", [0.5]), ("depth", "i", [12]), ("lut", "s", [1, 2, 3]), ("label", "c", list(b"seven"))]
save("byte2.hips2", hips2(2, 0, params), bytes(ramp(N * 2, 13)), ramp(N * 2, 13), frames=2)
u = ramp(N, 1999, 7, 65536)
save("ushort.hips2", hips2(1, 33, params[:1]), struct.pack(f"<{N}H", *u), u)
sb = [v - 128 for v in ramp(N, 19)]
save("sbyte.hips2", hips2(1, 32), struct.pack(f"<{N}b", *sb), sb)
d = [v * 1.125e10 - 7 for v in range(N)]
save("double.hips2", hips2(1, 6), struct.pack(f"<{N}d", *d), d)
rgb = bytes(ramp(N * 3, 23))
save("rgb.hips2", hips2(1, 35), rgb, rgb=rgb)
save("bgr.hips2", hips2(1, 41), bytes(rgb[i + 2 - 2 * (i % 3)] for i in range(N * 3)), rgb=rgb)
zrgb = b"".join(b"\0" + rgb[i * 3:i * 3 + 3] for i in range(N))
save("zrgb.hips2", hips2(1, 37), zrgb, rgb=rgb)

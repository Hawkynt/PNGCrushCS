"""wrap.py OUT BASE ENHANCEMENT|- RPU...: puts the units of a second layer and the metadata behind each access unit.
wrap.py --metadata OUT RPU...: writes the first metadata of each file behind a start code.

All films are H.265 byte streams with access unit delimiters; the RPU files are taken in turn, one for each access unit.
"""
import re
import sys

START = b"\0\0\0\1"


def access_units(path):
    data = open(path, "rb").read()
    at = [m.start() for m in re.finditer(START + b"\x46\x01", data)] + [len(data)]
    return [data[a:b] for a, b in zip(at, at[1:])]


def units(data):
    return [u.rstrip(b"\0") for u in re.split(b"\0\0\1", data) if u.strip(b"\0")]


def first(name):
    return next(p for p in open(name, "rb").read().split(START) if p)


if sys.argv[1] == "--metadata":
    open(sys.argv[2], "wb").write(b"".join(START + first(name) for name in sys.argv[3:]))
    sys.exit()

out, base, upper, *rpus = sys.argv[1:]
layers = access_units(upper) if upper != "-" else None
metadata = [first(name) for name in rpus]
with open(out, "wb") as film:
    for i, unit in enumerate(access_units(base)):
        film.write(unit)
        if layers:
            film.write(b"".join(START + b"\x7e\x01" + u for u in units(layers[i])[1:]))
        film.write(START + b"\x7c\x01" + metadata[i % len(metadata)])

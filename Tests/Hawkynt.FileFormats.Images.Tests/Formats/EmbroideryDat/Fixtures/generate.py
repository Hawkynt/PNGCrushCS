"""Builds the DAT fixtures beside this script and records what pyembroidery 1.5.1 reads from them.

Usage: python3 generate.py

No Barudan or Sunstar DAT with a known licence and a valid stitch block is public (the one
Embroidermodder test file, Star.dat, reads as an empty design in pyembroidery), and no program
writes either variant, so both fixtures are built here:

barudan.dat  pyembroidery's U01Writer output for a design without thread changes, minus the
             256-byte U01 header: the same records, from offset 0. Needle selections are left
             out because pyembroidery's DatReader fails on them (it calls a missing needle_out).
sunstar.dat  a 256-byte zero header and records encoded below from the layout DatReader.py reads:
             sign-magnitude X and Y bytes (Y upward) and a control byte.

<name>.stitches.txt is pyembroidery's DatReader reading of <name>.dat, one "x,y,COMMAND" line per
entry; <name>.pes is the pattern it read, written by pyembroidery's PesWriter.
"""
import io
import os
import sys

import pyembroidery as p

HERE = os.path.dirname(os.path.abspath(__file__))
NAMES = {p.STITCH: "STITCH", p.JUMP: "JUMP", p.TRIM: "TRIM", p.STOP: "STOP", p.END: "END",
         p.COLOR_CHANGE: "COLOR_CHANGE", p.NEEDLE_SET: "NEEDLE_SET", p.SLOW: "SLOW", p.FAST: "FAST"}


def dump(read, path):
    with open(path, "w", newline="\n") as out:
        for x, y, command in read.stitches:
            out.write("%d,%d,%s\n" % (x, y, NAMES[command & p.COMMAND_MASK]))


def barudan():
    pattern = p.EmbPattern()
    for x in range(0, 121, 8):
        pattern.stitch_abs(x, (x // 8 % 2) * 12)
    pattern.trim()
    pattern.move_abs(-150, 260)
    pattern.add_stitch_relative(p.SLOW)
    for i in range(10):
        pattern.stitch_abs(-150 + i * 9, 260 - (i % 2) * 14)
    pattern.add_stitch_relative(p.FAST)
    pattern.stitch_abs(-40, 200)
    pattern.add_stitch_relative(p.STOP)
    pattern.stitch_abs(-30, 190)
    pattern.end()
    stream = io.BytesIO()
    p.write_u01(pattern, stream)
    records = stream.getvalue()[0x100:]
    kept = bytearray()
    for at in range(0, len(records) - 2, 3):
        if 0x09 <= records[at] & 0x1F <= 0x17:
            continue
        kept += records[at:at + 3]
    return bytes(kept)


def sunstar_record(dx, dy, control):
    def axis(value):
        return (0x80 | -value) if value < 0 else value
    # Y is stored upward: DatReader negates it after decoding.
    return bytes([axis(dx), axis(-dy), control])


def sunstar():
    moves = [(0, 0, 0x84)]
    for i in range(12):
        moves.append((10, 8 if i % 2 == 0 else -8, 0x07))
    moves.append((0, 0, 0x80))           # trim
    moves.append((-100, 50, 0x04))       # jump
    moves.append((-27, 120, 0x04))
    for i in range(10):
        moves.append((-6, 9 if i % 3 else -4, 0x07))
    moves.append((15, -20, 0x87))        # colour change with a move
    for i in range(8):
        moves.append((12, 3 * (i % 2), 0x07))
    moves.append((0, 0, 0x80))           # trim, no move
    moves.append((40, 40, 0x80))         # trim with a move
    moves.append((5, 5, 0x07))
    moves.append((0, 0, 0x00))           # end
    return bytes(0x100) + b"".join(sunstar_record(*m) for m in moves)


def main():
    for name, data in (("barudan", barudan()), ("sunstar", sunstar())):
        path = os.path.join(HERE, name + ".dat")
        with open(path, "wb") as out:
            out.write(data)
        read = p.read(path)
        dump(read, os.path.join(HERE, name + ".stitches.txt"))
        p.write_pes(read, os.path.join(HERE, name + ".pes"))
        print(name, len(read.stitches), "entries")


if __name__ == "__main__":
    sys.exit(main())

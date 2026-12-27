"""Prints a file as pyembroidery reads it, in the notation of EmbroideryOracle.DumpScript."""
import sys
import pyembroidery as p
names = {p.STITCH: "STITCH", p.JUMP: "JUMP", p.TRIM: "TRIM", p.STOP: "STOP", p.END: "END",
         p.COLOR_CHANGE: "COLOR_CHANGE", p.SEQUIN_MODE: "SEQUIN_MODE", p.SEQUIN_EJECT: "SEQUIN_EJECT"}
def num(v):
    text = ("%.3f" % v).rstrip("0").rstrip(".")
    return "0" if text == "-0" else text
def field(v):
    return "" if v is None else str(v).replace(",", ";")
pattern = p.read(sys.argv[1])
for x, y, command in pattern.stitches:
    print("%s,%s,%s" % (num(x), num(y), names[command & p.COMMAND_MASK]))
for t in pattern.threadlist:
    if t is None:
        print("THREAD none")
    else:
        print("THREAD #%06x,%s,%s,%s" % (t.color & 0xFFFFFF, field(t.description), field(t.catalog_number), field(t.brand)))

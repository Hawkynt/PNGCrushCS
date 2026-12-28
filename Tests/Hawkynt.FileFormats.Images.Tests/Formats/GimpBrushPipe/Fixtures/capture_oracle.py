"""Writes down what GIMP 3 makes of brush pipes; runs inside GIMP.

GIH_IN has patterns of files parted by colons, GIH_OUT the table to write:
  gimp-console-3 -i -d -f -s --batch-interpreter=python-fu-eval -b "exec(open('capture_oracle.py').read())" --quit
One line for the pipe (name of the file, "pipe", brushes, name, spacing), then one for each brush
(name of the file, number, width, height, bytes a pixel, SHA-256 of the pixels as GIMP shows them).
"""
import glob
import hashlib
import os

from gi.repository import Gegl, Gimp, Gio


def text(image, name):
    parasite = image.get_parasite(name)
    return bytes(b & 255 for b in parasite.get_data()).split(b"\0")[0].decode("utf-8") if parasite else ""


lines = []
for path in sorted(p for pattern in os.environ["GIH_IN"].split(":") for p in glob.glob(pattern)):
    file = os.path.basename(path)
    image = Gimp.file_load(Gimp.RunMode.NONINTERACTIVE, Gio.File.new_for_path(path))
    layers = image.get_layers() if image else []
    if not layers:
        lines.append(f"{file}\trefused")
        continue
    lines.append("\t".join((file, "pipe", str(len(layers)), text(image, "gimp-brush-pipe-name"), text(image, "gimp-brush-pipe-spacing"))))
    for i, layer in enumerate(layers):
        width, height, depth = layer.get_width(), layer.get_height(), layer.get_bpp()
        kind = {1: "Y' u8", 2: "Y'A u8", 3: "R'G'B' u8", 4: "R'G'B'A u8"}[depth]
        data = bytes(layer.get_buffer().get(Gegl.Rectangle.new(0, 0, width, height), 1.0, kind, Gegl.AbyssPolicy.NONE))
        lines.append("\t".join((file, str(i), str(width), str(height), str(depth), hashlib.sha256(data).hexdigest())))
    image.delete()

with open(os.environ["GIH_OUT"], "w", encoding="utf-8", newline="\n") as out:
    out.write("\n".join(lines) + "\n")

"""Writes down what GIMP 3 makes of Photoshop brush files; runs inside GIMP.

GIMP takes them as brushes only, not as pictures, so each file goes into the brush folder for as long as it is asked.
ABR_IN has patterns of files parted by colons, ABR_OUT the table to write:
  gimp-console-3 -i -f -s --batch-interpreter=python-fu-eval -b "exec(open('capture_oracle.py').read())" --quit
One line for each brush: name of the file, the brush's own name, width, height, spacing, SHA-256 of the mask (255 is full paint).
"""
import glob
import hashlib
import os
import shutil

import gi

gi.require_version("Babl", "0.1")
from gi.repository import Babl, Gegl, Gimp

folder = os.path.join(Gimp.directory(), "brushes")
os.makedirs(folder, exist_ok=True)
lines = []
for path in sorted(p for pattern in os.environ["ABR_IN"].split(":") for p in glob.glob(pattern)):
    file = os.path.basename(path)
    Gimp.brushes_refresh()
    before = {brush.get_id() for brush in Gimp.brushes_get_list("")}
    copy = os.path.join(folder, "oracle.abr")
    shutil.copyfile(path, copy)
    try:
        Gimp.brushes_refresh()
        # They come sorted by name; their ids are in the order of the file.
        brushes = sorted((b for b in Gimp.brushes_get_list("") if b.get_id() not in before), key=lambda b: b.get_id())
        if not brushes:
            lines.append(f"{file}\trefused")
        for brush in brushes:
            info = brush.get_info()
            width, height = info.width, info.height
            data = bytes(brush.get_mask(width, height, Babl.format("Y' u8")).get(Gegl.Rectangle.new(0, 0, width, height), 1.0, "Y' u8", Gegl.AbyssPolicy.NONE))
            # The name of the file and a number stand in front of the brush's own name, a number behind it where it is not the first of that name.
            name = brush.get_name().removeprefix("oracle.abr-")
            name = "" if name.startswith(" #") or name.isdigit() else name
            lines.append("\t".join((file, name, str(width), str(height), str(brush.get_spacing()), hashlib.sha256(data).hexdigest())))
    finally:
        os.remove(copy)

with open(os.environ["ABR_OUT"], "w", encoding="utf-8", newline="\n") as out:
    out.write("\n".join(lines) + "\n")

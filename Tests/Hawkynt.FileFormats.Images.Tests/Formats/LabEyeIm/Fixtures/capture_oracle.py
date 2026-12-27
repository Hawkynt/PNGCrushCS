"""Prints what Pillow reads from IM files, one line a frame, for expected.tsv.

  python3 capture_oracle.py file.im ... > expected.tsv

Columns: file, frame, Pillow mode, width, height, frames, SHA-256 of the samples, SHA-256 of the frame as RGBA.
The samples are Pillow's own bytes of the frame (tobytes), except mode 1, which is given as one byte a pixel
(convert("L")). The RGBA column is "-" for I, F and I;16, which Pillow clamps to 8 bits where this package keeps or spreads them.
"""
import hashlib
import os
import sys
import warnings

from PIL import Image

warnings.simplefilter("ignore")


def sha(data):
    return hashlib.sha256(data).hexdigest()


for path in sys.argv[1:]:
    with Image.open(path) as im:
        for frame in range(im.n_frames):
            im.seek(frame)
            im.load()
            samples = im.convert("L").tobytes() if im.mode == "1" else im.tobytes()
            rgba = "-" if im.mode in ("I", "F", "I;16", "I;16L", "I;16B") else sha(im.convert("RGBA").tobytes())
            print("\t".join([os.path.basename(path), str(frame), im.mode, str(im.width), str(im.height),
                             str(im.n_frames), sha(samples), rgba]))

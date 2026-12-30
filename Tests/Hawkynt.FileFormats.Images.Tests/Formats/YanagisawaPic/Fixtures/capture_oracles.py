#!/usr/bin/env python3
"""Prints what other tools make of PIC files: file, tool, width, height, what was hashed, SHA-256.

capture_oracles.py <recoil2png> <wudump> <xvtool> <files...>        (needs Pillow)

recoil2png is RECOIL 7.0.1, its answer is RGB. Where it does not know a kind, xv's LoadPIC (xvpic.c) answers in RGB. FM Towns
in mode 5 is asked of wuimg's pic_parse and pic_decode as 16-bit codes, because xv shows white as 255 and RECOIL as 251.
wudump and xvtool are small programs around these functions that print a line with width and height and then the bytes.
"""
import hashlib, os, subprocess, sys, tempfile
from PIL import Image

recoil, wudump, xvtool, *files = sys.argv[1:]
for path in files:
    name = os.path.basename(path)
    if name == "fmtowns-5.pic":
        head, data = subprocess.run([wudump, path], capture_output=True, check=True).stdout.split(b"\n", 1)
        tool, kind, (w, h) = "wuimg", "codes", head.split()[:2]
    else:
        with tempfile.TemporaryDirectory() as folder:
            png = folder + "/x.png"
            # RECOIL takes the palette of a generic picture for one of the X68000.
            if not name.startswith(("generic-4", "generic-8", "xv8")) and subprocess.run([recoil, "-o", png, path], capture_output=True).returncode == 0:
                image = Image.open(png).convert("RGB")
                tool, kind, (w, h), data = "RECOIL", "rgb", image.size, image.tobytes()
            else:
                head, data = subprocess.run([xvtool, "read", path], capture_output=True, check=True).stdout.split(b"\n", 1)
                tool, kind, (w, h) = "xv", "rgb", head.split()[:2]
    print(name, tool, int(w), int(h), kind, hashlib.sha256(data).hexdigest(), sep="\t")

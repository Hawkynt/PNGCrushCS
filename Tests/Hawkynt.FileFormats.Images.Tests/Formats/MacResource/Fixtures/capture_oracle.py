"""What rsrcdump and deark make of resource forks, as a table: capture_oracle.py <deark> <folder of rsrcdump> <file>...

Each line: file, type, number, which picture of the resource, width, height, SHA-256 of the RGBA pixels (black where
nothing shows), and the tools that gave them. A picture on which they disagree ends the run. Needs Pillow.
"""
import collections
import contextlib
import glob
import hashlib
import io
import os
import subprocess
import sys
import tempfile

deark = sys.argv[1]
sys.path.insert(0, sys.argv[2])
from PIL import Image
from rsrcdump.icons import convert_1bit_icon_to_bgra, convert_4bit_icon_to_bgra, convert_8bit_icon_to_bgra
from rsrcdump.pict import convert_cicn_to_image, convert_pict_to_image, convert_ppat_to_image, convert_sicn_to_image
from rsrcdump.resfork import ResourceFork

FAMILIES = {b"ICN#": (32, 32), b"icl4": (32, 32), b"icl8": (32, 32), b"ics#": (16, 16), b"ics4": (16, 16), b"ics8": (16, 16),
            b"icm#": (16, 12), b"icm4": (16, 12), b"icm8": (16, 12)}
MASKS = {b"icl": b"ICN#", b"ICN": b"ICN#", b"ics": b"ics#", b"icm": b"icm#"}


def bare(data):
    """The resource fork of a file, by the wrappers' own offsets."""
    number = lambda at, size: int.from_bytes(data[at:at + size], "big")
    if data[:3] == b"\0\5\x16":
        for i in range(number(24, 2)):
            if number(26 + 12 * i, 4) == 2:
                return data[number(30 + 12 * i, 4):][:number(34 + 12 * i, 4)]
    if number(0, 4) != 256:
        pad = lambda length: (length + 127) // 128 * 128
        return data[128 + pad(number(120, 2)) + pad(number(83, 4)):][:number(87, 4)]
    return data


def shown(bgra, width, height, swap=True):
    result = bytearray(bgra[:4 * width * height])
    if swap:
        result[0::4], result[2::4] = result[2::4], result[0::4]
    for i in range(3, len(result), 4):
        if result[i] == 0:
            result[i - 3:i] = bytes(3)
    return hashlib.sha256(bytes(result)).hexdigest()


def by_rsrcdump(fork):
    """(type, number, index) -> (width, height, hash)"""
    result = {}
    for kind, resources in ResourceFork.from_bytes(fork).tree.items():
        for number, resource in resources.items():
            data, pictures = resource.data, []
            try:
                with contextlib.redirect_stdout(io.StringIO()):
                    if kind in FAMILIES:
                        width, height = FAMILIES[kind]
                        size = width * height // 8
                        owner = ResourceFork.from_bytes(fork).tree.get(MASKS[kind[:3]], {}).get(number)
                        mask = owner.data[size:2 * size] if owner else b"\xFF" * size
                        convert = {4: convert_4bit_icon_to_bgra, 8: convert_8bit_icon_to_bgra}.get(kind[3] - 48, convert_1bit_icon_to_bgra)
                        pictures = [(width, height, convert(data[:size * max(1, kind[3] - 48 if kind[3] != 35 else 1)], mask, width, height))]
                    elif kind == b"ICON" and len(data) == 128:
                        pictures = [(32, 32, convert_1bit_icon_to_bgra(data, b"\xFF" * 128, 32, 32))]
                    elif kind == b"cicn":
                        pictures = [convert_cicn_to_image(data)]
                    elif kind == b"ppat":
                        pictures = [convert_ppat_to_image(data)]
                    elif kind == b"ppt#":
                        places = [int.from_bytes(data[2 + 4 * i:6 + 4 * i], "big") for i in range(int.from_bytes(data[:2], "big"))]
                        pictures = [convert_ppat_to_image(data[at:]) for at in places]
                    elif kind == b"PICT":
                        pictures = [convert_pict_to_image(data)]
                    elif kind == b"SICN":
                        width, height, pixels = convert_sicn_to_image(data)
                        pictures = [(16, 16, pixels[at:at + 1024]) for at in range(0, len(pixels), 1024)]
            except AssertionError:
                pass  # rsrcdump insists on a bitmap in black and white
            for index, (width, height, pixels) in enumerate(pictures):
                if width:
                    result[kind.decode("mac_roman"), number, index] = (width, height, shown(pixels, width, height))
    return result


def by_deark(fork, order):
    """The same for the types deark draws itself; it numbers its files as the resources stand in the map."""
    result = {}
    with tempfile.TemporaryDirectory() as folder:
        path = os.path.join(folder, "fork")
        with open(path, "wb") as out:
            out.write(fork)
        subprocess.run([deark, "-q", "-m", "macrsrc", "-maxfiles", "9999", "-od", folder, "-o", "out", path], check=True)
        files = collections.defaultdict(list)
        for name in sorted(glob.glob(folder + "/out.*.png"), key=lambda name: int(os.path.basename(name).split(".")[1])):
            files[name.split(".")[-2]].append(name)
        for kind in ("cicn", "crsr", "CURS", "SICN"):
            keys = [key for key in order if key[0] == kind]
            assert len(keys) == len(files[kind]), (kind, len(keys), len(files[kind]))
            for key, name in zip(keys, files[kind]):
                picture = Image.open(name).convert("RGBA")
                result[key] = (*picture.size, shown(picture.tobytes(), *picture.size, swap=False))
    return result


for path in sys.argv[3:]:
    with open(path, "rb") as file:
        fork = bare(file.read())
    order = []
    for kind, resources in ResourceFork.from_bytes(fork).tree.items():
        for number, resource in resources.items():
            order += [(kind.decode("mac_roman"), number, i) for i in range(len(resource.data) // 32 if kind == b"SICN" else 1)]
    answers = {"rsrcdump": by_rsrcdump(fork), "deark": by_deark(fork, order)}
    for key in sorted(set().union(*answers.values()), key=lambda key: (key[0], key[1], key[2])):
        given = {tool: answer[key] for tool, answer in answers.items() if key in answer}
        assert len(set(given.values())) == 1, (path, key, given)
        width, height, digest = next(iter(given.values()))
        print(os.path.basename(path), *key, width, height, digest, "+".join(given), sep="\t")

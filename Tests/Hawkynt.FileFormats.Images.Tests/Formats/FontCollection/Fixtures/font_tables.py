"""Lists the tables of fonts as fontTools (MIT) reads them out of their containers.

    python3 font_tables.py [--name NAME] FONT...

One line a table: file, number of the font, version of the font, tag, length and SHA-256. The four bytes of head that
hold the checksum adjustment of a whole file are taken as zero, since they differ from one container to the next.

fontTools puts glyf and loca of a WOFF2 file together in its own way, so for the exact bytes of those the file is
unpacked by Google's woff2_decompress first and listed under its old name with --name.
"""

import hashlib
import sys

from fontTools.ttLib.sfnt import SFNTReader


def rows(path, name):
    with open(path, "rb") as file:
        start = file.read(12)
    count = int.from_bytes(start[8:12], "big") if start[:4] == b"ttcf" else 1
    for number in range(count):
        with open(path, "rb") as file:
            font = SFNTReader(file, checkChecksums=0, fontNumber=number)
            for tag in sorted(str(key) for key in font.keys()):
                data = font[tag]
                if tag == "head":
                    data = data[:8] + bytes(4) + data[12:]
                version = font.sfntVersion.encode("latin-1").hex()
                yield "\t".join((name, str(number), version, tag, str(len(data)), hashlib.sha256(data).hexdigest()))


def main(arguments):
    name = None
    if arguments[:1] == ["--name"]:
        name, arguments = arguments[1], arguments[2:]
    for path in arguments:
        for row in rows(path, name or path.replace("\\", "/").rsplit("/", 1)[-1]):
            print(row)


if __name__ == "__main__":
    main(sys.argv[1:])

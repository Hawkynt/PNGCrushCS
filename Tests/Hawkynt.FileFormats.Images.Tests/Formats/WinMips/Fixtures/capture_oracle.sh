#!/bin/sh
# Writes expected.tsv: what XnView's NConvert (format winm) makes of each grey picture, as 8-bit grey.
# One line per file: name, width, height, then NConvert's bytes in hexadecimal, its first row first.
# usage: NCONVERT=<path to nconvert> sh capture_oracle.sh grey.pic ... > expected.tsv
# Run with NConvert 7.x for Linux; it reads grey pictures only and fails on equal thresholds.
set -e
dir=$(mktemp -d)
for f in "$@"; do
  "$NCONVERT" -quiet -overwrite -in winm -out pgm -o "$dir/out.pgm" "$f" >/dev/null
  python3 -I - "$dir/out.pgm" "$(basename "$f")" <<'PY'
import sys
data = open(sys.argv[1], "rb").read()
fields = data.split(maxsplit=4)
width, height = int(fields[1]), int(fields[2])
pixels = data[len(data) - width * height:]
print(f"{sys.argv[2]}\t{width}\t{height}\t{pixels.hex()}")
PY
done
rm -r "$dir"

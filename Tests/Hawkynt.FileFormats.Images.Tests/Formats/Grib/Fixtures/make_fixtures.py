"""Makes the small GRIB files called made-*, one for each packing, order and grid no other fixture has, with ecCodes.

usage: make_fixtures.py <directory>        (needs eccodes)
"""

import math
import pathlib
import sys

import eccodes

TARGET = pathlib.Path(sys.argv[1])


def values(columns, rows, gaps):
    numbers = [round(280 + 12 * math.sin(i % columns / 3) + 0.7 * (i // columns), 3) for i in range(columns * rows)]
    return [eccodes.CODES_MISSING_DOUBLE if gaps and i % 7 == 3 else v for i, v in enumerate(numbers)]


def make(name, edition, packing, keys=None, gaps=False, columns=17, rows=11):
    message = eccodes.codes_grib_new_from_samples(f"regular_ll_sfc_grib{edition}")
    for key, value in ({"dataDate": 20260301, "Ni": columns, "Nj": rows, "latitudeOfFirstGridPointInDegrees": 60, "longitudeOfFirstGridPointInDegrees": 5,
                        "latitudeOfLastGridPointInDegrees": 60 - (rows - 1) * 0.5, "longitudeOfLastGridPointInDegrees": 5 + (columns - 1) * 0.25,
                        "iDirectionIncrementInDegrees": 0.25, "jDirectionIncrementInDegrees": 0.5, "bitsPerValue": 14} | (keys or {})).items():
        eccodes.codes_set(message, key, value)
    if gaps:
        eccodes.codes_set(message, "bitmapPresent", 1)
        eccodes.codes_set(message, "missingValue", eccodes.CODES_MISSING_DOUBLE)
    numbers = values(columns, rows, gaps)
    eccodes.codes_set_values(message, numbers)
    if packing != "grid_simple":
        eccodes.codes_set(message, "packingType", packing)
        if "orderOfSpatialDifferencing" in (keys or {}):
            eccodes.codes_set(message, "orderOfSpatialDifferencing", keys["orderOfSpatialDifferencing"])
        eccodes.codes_set_values(message, numbers)
    if eccodes.codes_get(message, "packingType") != packing:
        raise SystemExit(f"{name} is packed as {eccodes.codes_get(message, 'packingType')}, not {packing}")
    (TARGET / f"made-{name}").write_bytes(eccodes.codes_get_message(message))
    eccodes.codes_release(message)


for packing in ("complex", "complex_spatial_differencing", "ccsds", "png", "jpeg", "simple_log_preprocessing", "ieee"):
    for gaps in (False, True):
        make(f"{packing}{'-gaps' if gaps else ''}.grib2", 2, "grid_" + packing, gaps=gaps)
for scan in range(16):
    west, north, by_column, turns = (scan >> bit & 1 for bit in (3, 2, 1, 0))
    keys = {"iScansNegatively": west, "jScansPositively": north, "jPointsAreConsecutive": by_column, "alternativeRowScanning": turns}
    if west:
        keys |= {"longitudeOfFirstGridPointInDegrees": 9, "longitudeOfLastGridPointInDegrees": 5}
    if north:
        keys |= {"latitudeOfFirstGridPointInDegrees": 55, "latitudeOfLastGridPointInDegrees": 60}
    make(f"scan-{scan << 4:02x}.grib2", 2, "grid_simple", keys)
for packing in ("second_order_no_SPD", "second_order_SPD1", "second_order", "second_order_SPD3"):
    for gaps in (False, True):
        make(f"{packing}{'-gaps' if gaps else ''}.grib1", 1, "grid_" + packing, gaps=gaps)
ROTATED = {"gridType": "rotated_ll", "latitudeOfSouthernPoleInDegrees": -39.25, "longitudeOfSouthernPoleInDegrees": 18}
make("rotated.grib1", 1, "grid_simple", ROTATED)
make("rotated.grib2", 2, "grid_simple", ROTATED)


def constant_width():
    """GRIB 1 in groups whose numbers all have three bits, which ecCodes reads and does not write."""
    whole = [(i * 5 + i // 9) % 8 + 40 * (i // 10 % 6) for i in range(187)]
    groups = [whole[i:i + 10] for i in range(0, len(whole), 10)]
    bits = "".join("1" if i % 10 == 0 else "0" for i in range(len(whole)))
    first = "".join(f"{min(g):09b}" for g in groups)
    second = "".join(f"{v - min(g):03b}" for g in groups for v in g)

    def pad(text):
        text += "0" * (-len(text) % 8)
        return int(text, 2).to_bytes(len(text) // 8, "big")

    head = bytes([3]) + pad(bits) + pad(first)
    body = head + pad(second)
    body += bytes(len(body) + 1 & 1)
    section = (21 + len(body)).to_bytes(3, "big") + bytes([0x50, 0x80, 1, 0x42, 0x64, 0, 0, 9]) + (22 + len(head)).to_bytes(2, "big") + bytes([0x20, 0, 0])
    section += len(groups).to_bytes(2, "big") + len(whole).to_bytes(2, "big") + bytes(1) + body
    source = (TARGET / "made-second_order.grib1").read_bytes()
    end = 8 + int.from_bytes(source[8:11], "big")
    end += int.from_bytes(source[end:end + 3], "big")
    result = source[8:end] + section + b"7777"
    (TARGET / "made-second_order_constant_width.grib1").write_bytes(b"GRIB" + (8 + len(result)).to_bytes(3, "big") + b"\1" + result)


constant_width()

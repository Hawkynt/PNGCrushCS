"""Writes the ECAT 7 fixtures, laid out with nibabel's own header structures.

usage: make_fixtures.py <directory>        (needs nibabel and numpy)

tinypet.v is nibabel's test file (MIT, nibabel/tests/data). The others are made here: a main header and a
directory of matrices in block 2, every matrix a subheader block and the voxels after it, big-endian.
"""
import pathlib
import sys

import numpy
from nibabel import ecat

out = pathlib.Path(sys.argv[1])
BLOCK = 512
TYPES = {1: ">u1", 5: ">f4", 6: ">i2", 7: ">i4"}


def matrix_id(frame, plane=1, gate=1, data=0, bed=0):
    return (frame & 0x1FF) | ((bed & 0xF) << 12) | ((plane & 0xFF) << 16) | (((plane & 0x300) >> 8) << 9) | ((gate & 0x3F) << 24) | ((data & 0x3) << 30) | ((data & 0x4) << 9)


def write(name, frames, data_type, file_type=7, scale=1.0, calibration=1.0, order=None, sizes=(0.2, 0.2, 0.3125), offsets=(0, 0, 0), orientation=8):
    """frames: list of (x, y, z) arrays in frame order; order: the order they are stored in, by frame index."""
    order = order or list(range(len(frames)))
    header = numpy.zeros((), ecat.hdr_dtype.newbyteorder(">"))
    header["magic_number"] = b"MATRIX72v"
    header["sw_version"] = 74
    header["system_type"] = 962
    header["file_type"] = file_type
    header["isotope_name"] = b"F-18"
    header["isotope_halflife"] = 6586.2
    header["ecat_calibration_factor"] = calibration
    header["calibration_units_type"] = 1
    header["patient_id"] = b"phantom"
    header["patient_orientation"] = orientation
    header["num_planes"] = frames[0].shape[2]
    header["num_frames"] = len(frames)
    header["num_gates"] = 1
    header["plane_separation"] = sizes[2]

    blocks = [None]  # 1-based
    blocks.append(header.tobytes())
    directories = (len(frames) + 30) // 31
    first_directory = 2
    for _ in range(directories):
        blocks.append(b"")
    entries = []
    for index in order:
        voxels = frames[index]
        subheader = numpy.zeros((), ecat.subhdr_dtype.newbyteorder(">"))
        subheader["data_type"] = data_type
        subheader["num_dimensions"] = 3
        subheader["x_dimension"], subheader["y_dimension"], subheader["z_dimension"] = voxels.shape
        subheader["x_offset"], subheader["y_offset"], subheader["z_offset"] = offsets
        subheader["scale_factor"] = scale
        subheader["image_min"] = max(-32768, min(32767, int(voxels.min())))
        subheader["image_max"] = max(-32768, min(32767, int(voxels.max())))
        subheader["x_pixel_size"], subheader["y_pixel_size"], subheader["z_pixel_size"] = sizes
        subheader["frame_duration"] = 60000
        subheader["frame_start_time"] = 60000 * index
        subheader["annotation"] = b"frame %d" % (index + 1)
        data = numpy.asfortranarray(voxels).astype(TYPES[data_type]).tobytes(order="F")
        data += b"\0" * (-len(data) % BLOCK)
        start = len(blocks)
        blocks.append(subheader.tobytes())
        for at in range(0, len(data), BLOCK):
            blocks.append(data[at:at + BLOCK])
        entries.append((matrix_id(index + 1), start, len(blocks) - 1, 1))

    for d in range(directories):
        rows = entries[d * 31:(d + 1) * 31]
        following = first_directory + d + 1 if d + 1 < directories else first_directory
        previous = first_directory + d - 1 if d > 0 else 0
        table = numpy.zeros((32, 4), ">i4")
        table[0] = (31 - len(rows), following, previous, len(rows))
        for i, row in enumerate(rows):
            table[i + 1] = row
        blocks[first_directory + d] = table.tobytes()

    (out / name).write_bytes(b"".join(b.ljust(BLOCK, b"\0") for b in blocks[1:]))


ramp = numpy.arange(4 * 3 * 2).reshape((4, 3, 2), order="F")
write("float-frames.v", [numpy.sin(ramp / 3.0 + f) * 1000 for f in range(3)], 5, order=[1, 0, 2], offsets=(1.5, -2.0, 0.25))
write("int32-scaled.v", [ramp * 98765 - 1000000], 7, scale=0.5, calibration=3.0)
write("bytes.v", [(ramp * 11) % 256], 1, file_type=6, sizes=(0.1, 0.15, 0.2))
write("short-neurological.v", [ramp * 1301 - 15000, ramp * -977], 6, orientation=3)
write("many-frames.v", [numpy.full((2, 2, 1), f * 100 + 7) + numpy.arange(4).reshape((2, 2, 1)) for f in range(33)], 6)

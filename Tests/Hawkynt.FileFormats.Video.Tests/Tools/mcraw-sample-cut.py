"""Fetch two indexed original frames of the vendor's public sample, not the entire movie.

Test fixture preparation only: preserve the camera and frame items byte for byte,
rebuild a small video-only index, and do not claim to test the original audio.
"""
import hashlib
import re
import struct
import sys
import urllib.request

URL = "https://storage.googleapis.com/motioncamapp.com/samples/007-VIDEO_24mm-240328_141729.0.mcraw"
LIMIT = 32 * 1024 * 1024


def fetch(first, count):
    if not 0 < count <= LIMIT:
        raise ValueError(f"Unexpected sample range length {count}")
    requested = f"bytes={first}-{first + count - 1}" if first >= 0 else f"bytes=-{count}"
    req = urllib.request.Request(URL, headers={"Range": requested, "Accept-Encoding": "identity"})
    with urllib.request.urlopen(req, timeout=60) as response:
        match = re.fullmatch(r"bytes (\d+)-(\d+)/(\d+)", response.headers.get("Content-Range", ""))
        if response.status != 206 or not match:
            raise ValueError("Sample server did not honor the bounded byte-range request")
        start, end, size = map(int, match.groups())
        if start != (first if first >= 0 else size - count) or end - start + 1 != count:
            raise ValueError("Unexpected returned byte range")
        result = response.read(count + 1)
        if len(result) != count:
            raise ValueError("Truncated sample range")
        return result, size


def item(offset, expected):
    header, _ = fetch(offset, 8)
    kind, length = struct.unpack("<II", header)
    if kind != expected:
        raise ValueError(f"Expected item {expected}, found {kind} at {offset}")
    payload, _ = fetch(offset + 8, length)
    return header + payload


def main(destination):
    footer, size = fetch(-24, 24)
    kind, length, magic, count, offset = struct.unpack("<IIIIq", footer)
    if (kind, length, magic) != (0, 16, 0x8A905612) or count < 2 or offset + 16 * count != size - 24:
        raise ValueError("Vendor sample has an unsupported index")
    signature, _ = fetch(0, 8)
    if signature != b"MOTION \x03":
        raise ValueError("Vendor sample is not MotionCam v3")
    camera = item(8, 3)
    entries, _ = fetch(offset, 32)
    output = bytearray(signature + camera)
    index = bytearray()
    for at, timestamp in struct.iter_unpack("<qq", entries):
        if not 8 + len(camera) <= at < offset:
            raise ValueError("Frame offset is outside the source body")
        frame = item(at, 2)
        metadata = item(at + len(frame), 3)
        index += struct.pack("<qq", len(output), timestamp)
        output += frame + metadata
        print(f"Source frame at {at}, timestamp {timestamp}, SHA256 {hashlib.sha256(frame[8:]).hexdigest()}")
    # No audio chunks are selected by this video-only cut. A zero-entry index
    # retains the camera's declared audio geometry without fabricating samples.
    output += struct.pack("<IIqq", 4, 16, 0, 0)
    index_offset = len(output)
    output += index
    output += struct.pack("<IIIIq", 0, 16, 0x8A905612, 2, index_offset)
    with open(destination, "wb") as stream:
        stream.write(output)
    print(f"Vendor sample size {size}; two-frame fixture size {len(output)}; SHA256 {hashlib.sha256(output).hexdigest()}")


if __name__ == "__main__":
    main(sys.argv[1])

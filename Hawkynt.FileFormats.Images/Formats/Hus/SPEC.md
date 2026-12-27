# Husqvarna Viking HUS embroidery

Issue #1097. Read and write.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `HusReader.py`, `EmbCompress.py` and
  `EmbThreadHus.py`; libembroidery (zlib) `format-hus.c` for the header the writer fills in. See
  `THIRD-PARTY-NOTICE.pyembroidery.txt` and `THIRD-PARTY-NOTICE.libembroidery.txt`.
- Oracle: pyembroidery 1.5.1, on the 15 EmbroidePy HUS samples (Embroidermodder, Premier and
  Wilcom exports) and on everything the writer writes.

## Layout (little-endian, 42-byte header)

| Offset | Size | Field |
| ---: | ---: | --- |
| 0x00 | 4 | magic `5D FC C8 00` |
| 0x04 | 4 | record count (Embroidermodder files count the end record out) |
| 0x08 | 4 | colour count |
| 0x0C | 2 × 4 | extents: +X, +Y, −X, −Y (signed, tenths of a millimetre, Y up) |
| 0x14 | 4 | attribute stream offset |
| 0x18 | 4 | X stream offset |
| 0x1C | 4 | Y stream offset |
| 0x20 | 8 | kept as read |
| 0x28 | 2 | kept as read |
| 0x2A | 2 × colours | index into the 29-thread Husqvarna chart |

Each stream is compressed with the static-Huffman `-lh5-` scheme of LHA, read most significant bit
first: blocks of a 16-bit token count, a pre-table for the code lengths, the literal/length code,
the distance code, then tokens. One byte per record when expanded: attribute `0x80` stitch,
`0x81` jump, `0x84` colour change, `0x88` trim, `0x90` end; X and Y are signed relative moves.

## Behaviour

- The stitch list is pyembroidery's: absolute, Y down, a trim that moves first jumps, an end entry
  last. Any other attribute ends the design, as in pyembroidery.
- The header extents are exactly the bounds of the records in every sample; `ReadImageInfo` uses
  them for the canvas without expanding anything.
- Refused: a wrong magic, stream offsets out of order or past the end, a colour index outside the
  chart, a record count past the 4M cap, Huffman tables that are oversubscribed or refer outside
  themselves, back-references before the start of the output.
- The writer moves at most 127 per record, splitting longer moves into jumps, and writes each
  stream as stored blocks (every literal an 8-bit code). pyembroidery's own `compress()` writes the
  block size low byte first and so cannot be used for blocks of 256 bytes or more.
- `FromRawImage` digitizes like DST and maps each colour to the nearest chart thread.

## Verification

- The stitch lists and threads of six samples equal pyembroidery's (captured in
  `Tests/.../Formats/Hus/Fixtures/*.stitches.txt`; `generate.py` regenerates them), and live where
  pyembroidery is installed.
- pyembroidery reads every written file as this reader does; pictures in chart colours round-trip
  pixel for pixel. `[VerifiedBy(PyEmbroidery)]`.

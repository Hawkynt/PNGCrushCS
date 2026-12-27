# Janome JEF

Issue #1090. Read and write. JEF+ (`.jef+`) is not covered: no sample and no reference describes it.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `JefReader.py`, `JefWriter.py`, `EmbThreadJef.py`,
  and the nearest-colour rule of `EmbThread.py`. See `THIRD-PARTY-NOTICE.pyembroidery.txt`. The
  78-thread Janome chart is copied exactly.
- Oracle: pyembroidery 1.5.1 reads every fixture and every file the writer produces.

## Layout (little-endian)

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 4 | stitch offset = 0x74 + 8 x colour count |
| 4 | 4 | flags, 0x14 in every file seen |
| 8 | 14 | date, `yyyyMMddHHmmss` |
| 22 | 2 | zero |
| 24 | 4 | colour count (colour changes and stops + 1) |
| 28 | 4 | point count: stitches + 2 per jump and colour change + 1 for the end |
| 32 | 4 | hoop code (pyembroidery: 0 110x110, 1 50x50, 2 140x200, 3 126x110, 4 200x200; real files: 29) |
| 36 | 16 | design extents from the centre: left, top, right, bottom |
| 52 | 64 | four hoops (110x110, 50x50, 140x200, custom): distances of the design from each edge, left, top, right, bottom, or -1 x 4 where it does not fit |
| 116 | 4n | one Janome chart index per colour block (read as an absolute value) |
| | 4n | one thread type per block (0x0D) |
| offset | | stitch records |

## Stitch records

| Bytes | Meaning |
| --- | --- |
| `dx dy` (dx not `0x80`) | stitch; Y points up in the file |
| `80 01 dx dy` | colour change (the move is ignored on reading) |
| `80 02 dx dy` | jump (also trims, three in a row with no move) |
| `80 10` | end |

## Behaviour

- Chart index 0 names no thread: a colour change to it is read as a STOP and the entry dropped
  (pyembroidery). Other indices are taken modulo 79.
- After reading, pyembroidery's `interpolate_trims` runs with a 3 mm (30 unit) jump distance and
  clipping: a run of jumps reaching further gets a TRIM in front, a run returning where it started
  is removed. The writer writes nothing for TRIM, as pyembroidery does by default.
- Detection: stitch offset = 0x74 + 8 x colour count, a sane colour count, 14 ASCII digits of date.
- Refused: a header or stitch offset past the file, an unknown escape, no end record, no stitches.
- The writer recomputes the stitch offset and point count; hoop code, extents and hoop distances
  are kept from a read file and otherwise computed as pyembroidery does; the date defaults to
  `20000101000000` so that output is reproducible. Moves are split into steps of at most 127
  units; a STOP is written as a colour change to chart index 0 (and back to the thread after the
  next stop), as pyembroidery does.
- Colour indices: kept from a read file when their count still matches, otherwise the nearest
  chart thread by pyembroidery's red-mean distance, never the same index twice in a row for two
  different threads.
- `FromRawImage` uses the shared embroidery digitizer with the 78 chart threads.

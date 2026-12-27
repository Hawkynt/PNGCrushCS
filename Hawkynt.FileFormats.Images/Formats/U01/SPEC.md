# Barudan U01

Issue #1093. Read and write. Extensions `.u01`, `.u00`, `.u02`.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `U01Reader.py`, `U01Writer.py`. See
  `THIRD-PARTY-NOTICE.pyembroidery.txt`. libembroidery's `format-u01.c` (zlib) was read for
  comparison only; its writer is a stub.
- Oracle: pyembroidery 1.5.1, reading real files and reading what this writer wrote.

## Layout (little-endian)

| Offset | Size | Field |
| ---: | ---: | --- |
| 0x00 | 128 | ASCII `0` filler (every sample and pyembroidery's writer) |
| 0x80 | 2 | least X (signed) |
| 0x82 | 2 | minus the largest downward Y |
| 0x84 | 2 | largest X |
| 0x86 | 2 | minus the least downward Y |
| 0x88 | 4 | unknown, written 0 |
| 0x8C | 4 | records including the end record, plus one |
| 0x90 | 2 | X of the last point |
| 0x92 | 2 | Y of the last point, upward |
| 0x94 | 108 | zero |
| 0x100 | 3n | records |

The header extents are informative only: real files are off by one unit in places, so the canvas
is taken from the decoded records.

## Records

`control, |dy|, |dx|`. Control bit 7 is always set; bit 6 set means Y moves downward (pattern
sense), bit 5 set means X moves left. Bits 0-4 are the function:

| Function | Meaning |
| --- | --- |
| 0x00 | stitch |
| 0x01 | jump |
| 0x02 / 0x03 | fast, then stitch / jump if the record moves |
| 0x04 / 0x05 | slow, then stitch / jump if the record moves |
| 0x06 / 0x07 | trim (T1 top thread / T2 bobbin), then jump if the record moves |
| 0x08 | stop (C00), then jump if the record moves |
| 0x09-0x17 | select needle 1-15 (C01-C15), then jump if the record moves |
| 0x18 | end |

Anything else ends the reading, as in pyembroidery; that covers the `0x2B` postfix some machines
append.

## Behaviour

- Detection: the 128-byte ASCII-zero filler (at least 32 bytes of it when fewer are given).
- Refused: no filler, records that run out before an end record, a design with no stitches, a
  canvas over 2^28 pixels.
- The format names no colours. Needle `n` is drawn in the `n`-th colour of a fixed palette (the
  Brother chart without black), so a design that returns to a needle returns to its colour.
- Writing digitizes the picture as PES and DST do; up to fifteen colours each get a needle, more
  are folded into fifteen. Only the shapes and the split into needles survive; the colours become
  the needle palette.
- The writer splits long moves into records of the same kind (a long stitch stays sewn), reaches
  a command's position with a jump before the command record, writes speed changes as records of
  their own, and turns a colour change into the next needle.

## Verification

- Five real files (Embroidermodder `Star.u01`, zlib; EmbroidePy `spiralbox`, `scene`, `scene-me`,
  `random1-wilcom`, MIT) and one pyembroidery-written design: the stitch list equals
  pyembroidery's entry for entry, needle numbers included (`Fixtures/*.stitches.txt`).
- The drawn design matches the PES pyembroidery converted each file to: same frame, same pixels
  sewn, one colour per PES block.
- pyembroidery reads what this writer wrote as the same stitch list (live test, skipped without
  pyembroidery).

## Not covered

- FDR (Barudan floppy) has no public sample or description; it is not implemented.

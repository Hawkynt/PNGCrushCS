# Singer / Compucon XXX

Issue #1103. Read and write. Extension `.xxx`.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `XxxReader.py`, `XxxWriter.py`. See
  `THIRD-PARTY-NOTICE.pyembroidery.txt`. libembroidery's `format-xxx.c` (zlib) was read for
  comparison only.
- Oracle: pyembroidery 1.5.1, reading real files and reading what this writer wrote.

## Layout (little-endian unless stated)

| Offset | Size | Field |
| ---: | ---: | --- |
| 0x00 | 23 | zero |
| 0x17 | 4 | stitch records, the end escape not counted (writers differ by a few) |
| 0x1B | 12 | zero |
| 0x27 | 2 (4 written) | palette entries |
| 0x2D | 2 × 6 | width, height, last X, last Y (upward), minus least X, largest Y |
| 0xF2 | 2 | 0x20 |
| 0xFC | 4 | offset of the end escape (Wilcom writes 0) |
| 0x100 | | stitch records |

Records: two signed bytes `dx, dy` (Y upward) for a stitch; `7D` (or `7E`) and two 16-bit values
for a long move, read as a jump; `7F` escapes with two more bytes `dx, dy`: `01` jump, `03` trim
then jump if moving, `08` or `0A`-`17` colour change (distance ignored), `7F` or `18` end. Other
escapes are skipped. After the end escape: two bytes, then big-endian `00 RR GG BB` palette
entries (as many as the header counts or the file holds), then the writer's padding to 21 entries,
`00 FF FF FF` and `00 01`.

## Behaviour

- Detection: header bytes 0x00-0x16 and 0x1B-0x26 zero rule a file out; a whole file is claimed
  when its stitches reach an end escape, the stated stitch count is within 8 of what was read, and
  the end offset at 0xFC is the end escape's or zero.
- Refused: stitches that run out before an end escape, no stitches.
- Writing: digitized as PES and DST are; up to 21 colours are kept exactly (round trip lossless),
  more are folded into the chart. Long moves are split into records of the same kind, commands are
  reached with jumps first, a stop is written as a colour change (the only halt the format has);
  speed changes and needle numbers have no record and are dropped; sequins are refused.

## Verification

- Six real files (Embroidermodder `Star.XXX`, zlib; EmbroidePy `random1-me`, `random1-premier`,
  `scene-me-c`, `scene-wilcom-c`, `spiralbox`, MIT) and one pyembroidery-written design: stitch
  list and palette equal pyembroidery's. The drawings match the PES pyembroidery converts each
  to, except `random1-premier`, whose colour blocks sew nothing and get a needle-down from
  pyembroidery's PES writer.
- pyembroidery reads what this writer wrote as the same stitch list and palette (live test,
  skipped without pyembroidery).

# Brother PMV stitch pattern

Issue #1095. Read; stitch-level write.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `PmvReader.py` and `PmvWriter.py` (header, terminator
  and the length and width tables copied exactly). See `THIRD-PARTY-NOTICE.pyembroidery.txt`.
- Oracle: pyembroidery 1.5.1 on the EmbroidePy `random1.pmv` and on what the writer writes.

## Layout (little-endian)

`#PMV0001`, 36 dots and a fixed header up to 0x64. Then blocks of a 16-bit point count and a 16-bit
length; a length of 256 or more ends the points. A point is an X byte, a step along the seam
(above 32 minus 64), and a Y byte, an offset across it from the seam (above 16 minus 32), stored
pointing up. The writer's tail holds the machine's length and width tables.

## Behaviour

- A PMV is a MyCustomStitch utility stitch for a Brother sewing machine, not an embroidery design:
  one thread, at most 100 points, about 8 mm across. Points stay in the file's unit, a quarter of a
  millimetre (pyembroidery multiplies by 2.5).
- The writer writes stitch patterns of up to 100 points with steps of −31 to 32 and offsets of −15
  to 16, and refuses anything else. The format registers no picture writer: no digitized picture
  fits those limits.
- `random1.pmv` holds X bytes with the top bit set, which pyembroidery reads as steps up to 191; the
  reader reads them so, and the writer refuses to write them.
- Refused: no `#PMV`, points running past the end of the file (pyembroidery fails on those with a
  Python error, as on the EmbroidePy `spiralbox.pmv`).

## Verification

- random1.pmv reads as pyembroidery reads it (captured, and live); pyembroidery reads written
  patterns as the reader does.

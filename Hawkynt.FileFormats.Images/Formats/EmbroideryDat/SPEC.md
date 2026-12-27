# Barudan / Sunstar DAT

Issue #1093. Read only. Extension `.dat`.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `DatReader.py`. See
  `THIRD-PARTY-NOTICE.pyembroidery.txt`. libembroidery's `format-dat.c` (zlib) reads a different
  layout and has no writer; it was not followed.
- Oracle: pyembroidery 1.5.1's `DatReader`.

## Layouts

**Barudan**: U01 records (see `Formats/U01/SPEC.md`) from offset 0, with no header. Every control
byte, the end record's included, has bit 7 set.

**Sunstar**: a 256-byte header (not interpreted), then three-byte records `x, y, control`. `x`
and `y` are sign-magnitude (bit 7 the sign, Y stored upward):

| Control | Meaning |
| --- | --- |
| 0x07 | stitch |
| 0x84 | stitch ("initialised" record) |
| 0x04 | jump |
| 0x80 | trim, then jump if the record moves |
| 0x87 | colour change, then jump if the record moves |
| 0x00 | end |

## Behaviour

- Barudan is tried first, Sunstar second, as pyembroidery does.
- Differences from pyembroidery: a Barudan needle selection reads as one (pyembroidery calls a
  missing `needle_out` and fails); a failed Barudan reading does not leave its stitches in front of
  the Sunstar ones; an unknown Sunstar control byte refuses the file instead of ending it; both
  layouts must reach their end record.
- Detection (`.dat` is shared with SPOT and others): a Barudan file from the records in a
  detection peek (at least 8, each with bit 7 and a known function) or from the whole file (at
  least 8 records before the end); a Sunstar file only from the whole file, with at least 8
  stitches and at most 24 bytes after the end record.
- No colours: Barudan needles and Sunstar blocks get the fixed palette.
- No writer: nothing public writes either variant, and Sunstar's header is not described.

## Verification

- No public DAT with a known licence and a readable stitch block exists (Embroidermodder's
  `Star.dat` reads as an empty design in pyembroidery and is refused here). Both fixtures are built
  by `Fixtures/generate.py`: Barudan from pyembroidery's U01 records, Sunstar from the layout above.
  The stitch lists equal pyembroidery's reading, and the drawings match the PES it converts them to.

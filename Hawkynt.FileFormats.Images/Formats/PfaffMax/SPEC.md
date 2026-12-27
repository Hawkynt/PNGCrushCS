# Pfaff MAX embroidery

Issue #1102. Read only.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `MaxReader.py`. See
  `THIRD-PARTY-NOTICE.pyembroidery.txt`.
- Oracle: pyembroidery 1.5.1 on a synthetic file built from that layout (committed) and on
  Embroidermodder's `shamrockin.max`, which is CC BY-NC-SA and therefore read only from the
  directory `EMBROIDERY_CORPUS` names, never committed.

## Layout (little-endian)

`VCSM`, header fields up to 0xD5, a 32-bit stitch count at 0xD5, then per stitch a 24-bit signed
X, a byte, a 24-bit signed Y and a byte. Every record is a stitch.

## Behaviour

- Coordinates stay in the file's unit (pyembroidery multiplies by 1.235); the picture is drawn in it.
- Refused: no `VCSM`, fewer records than counted.
- No writer: libembroidery's MAX writer puts the side bytes first and no count, which neither reader
  reads.

## Verification

- The synthetic file's stitches equal pyembroidery's (captured, and live); shamrockin.max agrees
  with pyembroidery behind `EMBROIDERY_CORPUS`.

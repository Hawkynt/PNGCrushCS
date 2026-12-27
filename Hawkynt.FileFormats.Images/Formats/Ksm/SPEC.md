# Pfaff KSM embroidery

Issue #1102. Read only.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `KsmReader.py`. See
  `THIRD-PARTY-NOTICE.pyembroidery.txt`.
- Oracle: pyembroidery 1.5.1 on the EmbroidePy KSM samples.

## Layout

A 512-byte header of spaces and zeros, then three-byte records: a Y magnitude, an X magnitude and
a control byte whose bits 0x40 and 0x20 negate Y and X. The control's low five bits are the command:
0 sews, 0x07/0x13/0x1D trim, 0x17–0x19/0x1B sew again, 0x0B–0x12 select needle 1–8, 0x05 stops,
0x08 and anything else ends.

## Behaviour

- The stitch list is pyembroidery's, including needle selections. No colours are stored; threads
  come from the fallback palette.
- Detected by content only when the header opens with a space and is blank; a header of zeros reads
  but is not claimed, since countless files start that way.
- No writer: libembroidery's KSM writer writes two-byte EXP-like records its own reader does not
  read, and pyembroidery writes none.

## Verification

- Stitch lists of three samples equal pyembroidery's (captured, and live).

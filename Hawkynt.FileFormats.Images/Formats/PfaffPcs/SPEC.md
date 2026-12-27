# Pfaff PCS (PCD, PCQ) and PCM embroidery

Issue #1102. Read and write.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `PcsReader.py` and `PcmReader.py` (the 16-colour
  Macintosh table copied exactly); libembroidery (zlib) `format-pcs.c` for the layout the writers
  follow. See the two notices.
- Oracle: pyembroidery 1.5.1 on the EmbroidePy samples and on everything the writers write.

## Layout

PCS (`.pcs`, `.pcd`, `.pcq`; little-endian): version `'2'`, hoop (0–3), a 16-bit colour count, then
per colour R, G, B and a zero, a 16-bit stitch count and nine-byte records: a side byte, a 24-bit
X, a side byte, a 24-bit Y (stored pointing up), a control byte.

PCM (big-endian): version, hoop, a 16-bit count of table indices, the indices (16 bits each), the
stitch count, then records of a 24-bit X, a side byte, a 24-bit Y, a side byte and the control.

Control 0 is a stitch, bit 1 a colour change, bit 4 a jump; anything else ends. A colour change's
first side byte names the colour slot (PCS) or table entry (PCM). Every sample opens with one.

## Behaviour

- Coordinates stay in the file's unit, a sixth of a millimetre (pyembroidery multiplies by 5/3), so
  files round-trip exactly; the picture is drawn in that unit. The other side bytes are fractions
  and ignored, as in pyembroidery.
- Records run to the end of the file whatever the stitch count says, as pyembroidery reads them; a
  trailing partial record ends the design.
- Detected by content (shared `.pcs` with PhotoChrome PCS and `.pcd` with Kodak Photo CD): version
  `'2'`, a hoop up to 3, 1–16 colours with zero padding, and the first records' control bytes in
  {0, 1, 3, 4}.
- The writers open with the colour change selecting the first thread unless the list opens with one.
  PCS holds 16 colours; `FromRawImage` folds a picture into them. PCM maps threads to the table.
- Not `[VerifiedBy]`: the writer oracle compares in tenths of a millimetre, and the native unit is
  not a whole number of them; the live tests here compare pyembroidery's reading of written files
  with the readers' instead.

## Verification

- Stitch lists of five PCS/PCD/PCQ and two PCM samples equal pyembroidery's (captured, and live);
  PCS palettes and PCM table indices equal pyembroidery's thread lists.
- pyembroidery reads what both writers write as the readers do; PCS pictures round-trip pixel for
  pixel.

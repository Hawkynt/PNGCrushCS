# Husqvarna Viking / Pfaff VIP embroidery

Issue #1097. Read and write.

## Provenance

- Rung 1, converted: libembroidery (zlib) `format-vip.c` for the header, the colour scrambling and
  the 400-byte `vipDecodingTable`, copied exactly. See `THIRD-PARTY-NOTICE.libembroidery.txt`.
- No oracle reads VIP: pyembroidery has no VIP reader and libembroidery's crashes on every sample.
  The EmbroidePy samples come with HUS and PCS exports of the same designs, which pyembroidery
  does read; the VIP samples are held to those.

## Layout (little-endian)

The HUS header (see `Formats/Hus/SPEC.md`) with the magic `5D FC 90 01`, then:

| Offset | Size | Field |
| ---: | ---: | --- |
| 0x2A | 4 | offset of the thread block: `0x2E + colours × 8` |
| 0x2E | 4 × colours | colours, scrambled |
| … | | thread block, up to the attribute stream |

Colour byte `i` (red, green, blue, then a zero) is `stored[i] ^ table[i] ^ stored[i-1]`, `stored[-1]`
being 0. The thread block holds a 32-bit 1 per thread, a 32-bit 0 and a 16-bit 0, then, in some
exports, the design name in UTF-16. The three streams are compressed and decoded as in HUS.

## Behaviour

- Stitches as HUS. Colours as stored (VIP names RGB, not a chart).
- The thread block is kept as read, so a file read and written again has the same header bytes up
  to the streams; the writer writes the plain block for new files.
- Refused: a wrong magic, more colours than the key covers (100), colours running past the
  attribute stream or the file, everything HUS refuses.

## Verification

- The streams of the Embroidermodder and Premier VIP samples equal pyembroidery's reading of the HUS
  of the same design, entry for entry, on all ten. Wilcom's VIPs are one record shorter than its
  HUS: every entry agrees but the last stitch, whose move the VIP's end record carries.
- The descrambled colours equal the PCS colour tables exported from the same designs.
- The header extents equal the HUS headers' on all 15 samples.
- The writer's output reads back pixel for pixel; no external reader exists to check it.

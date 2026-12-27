# Singer / Husqvarna CSD embroidery

Issue #1104. Read only.

## Provenance

- Rung 1, converted: libembroidery (zlib) `format-csd.c`: the mask generator, its constants and
  seed, the mask lengths, the header and the records, copied exactly. See
  `THIRD-PARTY-NOTICE.libembroidery.txt`.
- Oracle: libembroidery's `sew` (built from commit b6ce12c) on the EmbroidePy CSD samples;
  pyembroidery has no CSD reader. Cross-check: pyembroidery's reading of the HUS Wilcom exported
  from the same designs.

## Layout

Bytes 8 onwards are descrambled: byte `i` is `(stored ^ xorMask[i mod 501]) - subMask[i mod 479]`,
the masks being the high bytes of successive states of the generator `s = s × 0x41C64E6D + 0x3039`
from seed 0x0C, 479 substitution bytes first. Then:

| Offset | Size | Field |
| ---: | ---: | --- |
| 0x00 | 8 | identifier, not scrambled; `7C ?? C3` starts the only variant seen |
| 0x08 | 16 × 3 | palette, RGB |
| 0x38 | 2 | kept as read |
| 0x3A | 14 | colour order: the palette entry of each block |
| 0x48 | 3 × n | records: flags, Y magnitude, X magnitude |

Flag bit 0x20 negates X, 0x40 negates Y (stored pointing up). The low five bits are 0 for a
stitch, have 0x0C set for a colour change and are otherwise a move. `F8`, `87` and `91` end.

## Behaviour

- The colour change every file opens with selects the first thread and is not recorded; later ones
  are. Thread `k` is `palette[order[k mod 14]]`.
- Refused: the second, offset-scrambled variant libembroidery describes (no file found), a file cut
  inside its header.
- No writer: nothing writes CSD to check one against.

## Verification

- Stitch lists of three samples equal libembroidery's (captured; libembroidery's TRIM read as JUMP).
- Without the stitch the CSD repeats after each colour change, the stitch lists equal pyembroidery's
  reading of the HUS of the same design.

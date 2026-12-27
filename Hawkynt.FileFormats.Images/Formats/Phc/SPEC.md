# Brother PHC embroidery

Issue #1095. Read only.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `PhcReader.py`; the PEC stitches and duplicate-colour
  stops as for PHB (see `Formats/Phb/SPEC.md`). See `THIRD-PARTY-NOTICE.pyembroidery.txt`.
- Oracle: pyembroidery 1.5.1 on a synthetic file built from that layout. The one public PHC,
  Embroidermodder's `test/Star.phc`, is broken: pyembroidery fails on it and libembroidery reads
  three stitches.

## Layout (little-endian)

`#PHC` and four version characters. At 0x4D a 16-bit thread count and one chart index per thread.
`p = u16[0x30] + byte[0x2B]`; `p += 2 + u16[p]`; `p += 4 + u32[p] + 10`. At `p` is the PEC colour
count; the stitches start that count plus 0x1D bytes after it.

## Behaviour

- As PHB. `.phc` is shared with PhotoChrome; the `#PHC` magic decides.

## Verification

- The synthetic file (jumps, a trim, long and short moves, colour changes, a duplicate colour turned
  into a stop) reads as pyembroidery reads it (captured, and live).

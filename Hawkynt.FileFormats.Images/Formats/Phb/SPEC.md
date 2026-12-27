# Brother PHB embroidery

Issue #1095. Read only.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `PhbReader.py` and
  `EmbPattern.interpolate_duplicate_color_as_stop`. The PEC stitches are read by the PES package's
  `PesReader.ReadPecStitches`, converted from `PecReader.read_pec_stitches`. See
  `THIRD-PARTY-NOTICE.pyembroidery.txt`.
- Oracle: pyembroidery 1.5.1 on Embroidermodder's `test/Star.phb` (zlib).

## Layout (little-endian)

`#PHB` and four version characters. At 0x71 a 16-bit thread count and one Brother chart index per
thread. The PEC block is found by a chain of lengths: `p = 0x52 + u32[0x54]`; `p += u32[p] + 2`;
`p += u32[p]`. At `p + 14` is the PEC colour count; the stitches start that count plus 0x15 bytes
after it.

## Behaviour

- PEC stitches: `FE B0 xx` changes colour, `FF 00` ends; one-byte 7-bit or two-byte 12-bit moves,
  the long form's 0x10 a jump and 0x20 a trim. Stitches that run to the end of the file without
  `FF 00` end there, as in pyembroidery (Star.phb does).
- Two consecutive colour blocks with the same chart index become one block with a stop between.
- Threads are PES chart entries, the index as catalogue number. pyembroidery's Brother chart differs
  from the PES package's in a few colours (index 3 is #008777 there, #308777 here); the tests
  compare the index.
- Refused: no `#PHB`, a thread list or length chain running past the end.

## Verification

- Star.phb's stitch list equals pyembroidery's (captured, and live); its thread indices too.

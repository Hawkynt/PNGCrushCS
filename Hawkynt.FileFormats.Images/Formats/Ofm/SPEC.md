# Melco DesignShop OFM (pre-v11)

Issue #1100. Read only: the embedded preview. Extension `.ofm`.

## Provenance

- Container: the package's compound-file reader (`Formats/Fpx/CompoundFile.cs`, [MS-CFB]).
- Rung 1, read for orientation: libembroidery `format-ofm.c` (zlib). It expects expanded stitches
  (`CExpStitch` objects) that the only public sample does not contain, so it was not followed.
- Rung 3/4: Just Solve the File Format Problem "OFM"; PRONOM fmt/1958 (v11, RIFF) and fmt/1959
  (pre-v11).
- Oracle for the preview: Pillow 13, decoding the `Design Icon` bitmap of the sample.

## Layout

A compound file with the streams `EdsIV Object` (an MFC `CArchive` of digitizing objects),
`Design Icon` (32-bit value, 4 in the sample, then a complete BMP; the sample's is 74×65, 8-bit
RLE8), `Design Status` and `McJob`. A class in the archive is introduced by `FF FF`, a 16-bit
schema, a 16-bit name length and the ASCII name.

## Behaviour

- Detection: a compound file with an `EdsIV Object` stream; checked before FlashPix, which claims
  any compound file. Other `.ofm` files (office form templates, also compound files) are refused.
- Read: the preview, the 32-bit prefix, the archive's class names, the stream list.
- Not read: the design itself. The sample's archive holds objects (`CWalk`, `CCmplxFill`,
  `CColumn1`, `CManual`, ...) whose stitches DesignShop's digitizing engine generates; no
  expanded stitch list is stored, and the object records are undocumented.
- Not read: DesignShop v11+ OFM (RIFF based); no sample exists.
- No writer: nothing free writes OFM, and a container with only a preview would not open in
  DesignShop.

## Verification

- The sample, Melco's FEB03.ofm (Wayback copy of the 2003 newsletter, no licence, so not
  committed), is read by an explicit test when `EMBROIDERY_CORPUS` points at it: detected, 74×65
  icon whose RGB pixels hash to Pillow's decode, the eight class names listed.
- The other tests build containers with the same streams.

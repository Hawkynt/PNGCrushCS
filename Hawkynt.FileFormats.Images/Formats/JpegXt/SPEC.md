# JPEG XT (`.jxt`, ISO/IEC 18477)

Issue #560. Read and write. A JPEG XT file is a legacy JPEG that every decoder shows, plus
extension layers in APP11 segments that a JPEG XT decoder merges with it: more bits per sample
(part 6, intermediate range), half-float HDR (part 7 profile C), lossless coding (part 8) and an
alpha channel (part 9). This package decodes the integer profiles bit-exactly as the ISO reference
software does and writes lossless files.

## Provenance

- **Rung 2, oracle and specification only:** the ISO/IEC 18477-5 reference software,
  [thorfdbg/libjpeg](https://github.com/thorfdbg/libjpeg) (GPL-3.0), commit `702114c`.
  No code was copied or transliterated. Its `jpeg` command line tool wrote every test
  vector from synthetic inputs and decoded them to the expected outputs; the box syntax, the merging
  arithmetic and the residual coding rules below were worked out from its behaviour and from the
  published descriptions (T. Richter et al., "The JPEG XT suite of standards", and
  ISO/IEC 18477-3/-6/-7/-8/-9 summaries in the JPEG committee's white papers). Constants that
  define the format (box types, the fixed-point IDCT constants, the YCbCr matrix at 13 fractional
  bits) are the published values.
- **Rung 1, structure only:** the inverse DCT follows the Loeffler-Ligtenberg-Moschytz
  factorisation of the IJG `jidctint.c` (IJG licence), with nine fractional bits as the XT
  reference decoder uses, so that lossless files reconstruct exactly. No IJG source is included.
- **Rung 1, considered and not used:** Dolby's JPEG-HDR sample (BSD) decodes the `DD` segment
  syntax of the legacy JPEG-HDR (part 2). The only real-world sample found (Wikimedia, the
  Ward/Simmons `HDR_RI ver=11` syntax) is a different, older layout that Dolby's code does not read
  either. Part 2 is not implemented; see refusals.

## Layout

```
FF D8                                   SOI
FF E0 ... JFIF                          optional, any APPn
FF EB Le 'J' 'P' En(16) Z(32) LBox(32) TBox(32) [XLBox(64)] payload...
                                        one APP11 segment per piece of a box
...                                     legacy tables, frame, scans
FF D9                                   EOI
```

- A box is identified by its type and enumerator `En`; its pieces are concatenated in `Z` order
  (Z counts from 1). `LBox` is the whole box length including its eight-byte header; `LBox = 1`
  announces a 64-bit `XLBox`. Every piece repeats the box header.
- Boxes read: `ftyp` (brand `jpxt`; compatibility `irfp` part 6, `xrad` profile C, `xrrf`
  profile D, `lsfp` part 8, `xrdd`/`xrxd` profiles A and B), `LCHK` (checksum of the legacy
  entropy-coded bytes, Fletcher style: `c1 += b mod 255`, `c2 += c1 mod 255`, value `c2 << 8 | c1`),
  `SPEC` and `ASPC` (merging specification superboxes), `TONE` (lookup tables), `CURV`
  (parametric curves), `RESI` (residual codestream), `FINE` (hidden legacy refinement scans),
  `RFIN` (hidden residual refinement scans), `ALFA`, `AFIN`, `ARES`, `ARRF` (alpha codestream,
  its refinement, residual and residual refinement).
- `SPEC` sub-boxes: `RSPC` (hidden bits: high nibble legacy, low nibble residual), `OCON` (high
  nibble extra output bits `Rb`, flags 8 lossless, 4 cast to half float, 2 clamp, 1 output lookup),
  `LDCT`/`RDCT` (0 fixed-point IDCT, 2 integer lifting, 3 bypass; low nibble noise shaping),
  `LTRF`/`RTRF`/`CTRF` (0 zero, 1 identity, 2 YCbCr, 3 JPEG-LS, 4 RCT, 5+ free-form),
  `LPTS`/`QPTS`/`RPTS` (table index per component), `CURV`, `AMUL` (alpha mode and matte colour).
- Residual codestreams are JPEGs with their own frame markers: `SOF B1` (sequential: no DC
  prediction, every coefficient coded like an AC one from position 0, symbol `0x10` for -32768
  with a four-bit run), `SOF B2` (progressive) and `SOF B3` (large range: `R0` symbols with
  `R > 0` extend the magnitude categories). A residual may also be an ordinary `SOF C0/C1/C2`.
- Hidden bits: with `H` hidden bits every scan of the layer is decoded with its successive
  approximation shifted up by `H`; the `H` low bit planes come from refinement scans in the
  `FINE`/`RFIN` boxes (one scan per box, in enumerator order, with their own tables).

## Reconstruction

The legacy and residual layers are dequantised and inverse transformed in fixed point
(coefficients pre-shifted by four bits, nine fractional bits in the IDCT), colour transformed with
a 13-bit fixed-point YCbCr matrix, mapped through the output lookup (TONE table, CURV curve or the
default linear stretch from `8 + H` to `8 + Rb` bits) and merged with the residual as
`out = L(legacy) + R(residual) - offset`. Lossless files wrap modulo `2^(8+Rb)`; half-float output
reinterprets the 16-bit result as an IEEE 754 binary16 after the sign-magnitude fold.

## Mapping to pictures

| Coded | `RawImage` |
|---|---|
| 8-bit, no residual or `Rb = 0` | `Rgb24` / `Gray8` (`Rgba32` / `GrayAlpha16` with alpha) |
| 9 to 16 bits | `Rgb48` / `Gray16` (bit-replicated to 16), `Rgba64` / `GrayAlpha32` |
| half float (`OCON` flag 4) | `RgbF16` / `GrayF16`, `RgbaF16` / `GrayAlphaF16` |

`JpegXtFile` keeps the coded samples (`Bits`, `IsHalfFloat`, `Samples`, `Alpha`, `AlphaMode`).
When the `LCHK` checksum does not match, the legacy picture was edited after the extension was
made; the extension is then dropped and `ExtensionDiscarded` is set.

## Writer

Lossless part 8 coding inside the integer profile:

- Legacy layer: the samples' top eight bits (integers) or `(x/(1+x))^(1/2.2)` (half floats),
  coded baseline at quality 90 without subsampling by the JPEG package's encoder.
- `SPEC`: `LTRF` YCbCr, `RTRF` identity, `RDCT` bypass, `LDCT` fixed point, `OCON` lossless with
  `Rb = bits - 8` (and the half-float flag); for half floats a `TONE` table inverting the tone
  curve, selected by `LPTS`.
- Residual: the writer reconstructs the legacy layer exactly as a decoder does and codes
  `(original - prediction) mod 2^bits`, centred on zero, as one interleaved `SOF B1` scan with a
  quantiser of one and an optimised Huffman table. Identity plus bypass makes every residual fit
  sixteen bits, so no picture is refused.
- Alpha (8 or 16 bits) is a second lossless layer of the same kind in `ALFA`/`ARES` with an `ASPC`
  naming regular composition. `ftyp` names `jpxt` with `lsfp` (and `acfp` with alpha).
- Single-precision float input is rounded to half precision; half-float alpha to eight bits.

## Detection

By content only, at priority 5 (before JPEG): the file starts `FF D8` and one of the marker
segments before the first scan is an APP11 segment starting `JP` with room for a box header. A
plain JPEG, an Ultra HDR JPEG (gain map in APP1/APP2), an MPO, a JPEG-LS file and a legacy
JPEG-HDR file (`HDR_RI` or `DD` APP11 segments) do not match and stay with their own readers.
The extension `.jxt` is the package's own; `.jpg` files are claimed by signature only.

## Refusals (by name)

- JPEG XT profiles A and B (part 7, brands `xrdd`/`xrxd`, `FTON`/`FTRX` boxes, `CTRF`/`DTRF`/
  `STRF`, `CPTS`/`DPTS`/`SPTS`/`PPTS`): `NotSupportedException`. The reference software refuses
  them as well.
- Free-form colour transformations (`MTRX`, transformation index 5 and up), the JPEG-LS
  transformation index, the integer lifting DCT (`LDCT`/`RDCT` 2).
- Chroma subsampling in any layer, two- and four-component layers.
- Arithmetic coding (`SOF C9-CB`, `B9-BB`), lossless predictive and hierarchical frames
  (`SOF C3`, `C5-C7`, `CD-CF`), JPEG-LS (`SOF F7`) inside a layer, DNL-defined heights.
- Floating-point alpha.
- Legacy JPEG-HDR (part 2): not detected as JPEG XT; the JPEG reader shows its legacy picture.

## Limits

- At most 2^25 samples per layer; a sequential frame that declares more blocks than its scan bytes
  could hold is refused before allocating.
- `TONE` tables at most 2^16 entries; `CURV` tables at most 2^20 entries.

## Verification

- 14 files written by the reference `jpeg` tool (profile C with and without hidden residual
  bits and progressive coding, part 6 at 8 and 12 bits, part 8 lossless at 8 and 16 bits with RCT
  and identity transforms, half-float lossless, near-lossless with and without noise shaping, four
  hidden legacy bits, alpha, a file with only the ftyp box) decode bit-exactly to the tool's own output (SHA-256 of the samples
  in the tests).
- Files written here (16-bit RGB and grey, 8-bit, half float, 8-bit with alpha) decode with the
  reference tool to exactly the samples written, alpha included (checked locally; the tool cannot
  run in CI, so the tests check the round trip through this decoder).

## Unverified

- Profile D (`xrrf`) and part 6 files with a residual coded with a DCT other than the fixed-point
  one were not produced by the reference tool and are untested.
- Restart markers inside residual scans, `SOF B3` large-range residuals and `TONE` tables with
  32-bit entries follow the reference syntax but have no test file.

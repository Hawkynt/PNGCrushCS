# Apple Intermediate Codec (`icod`)

Apple's intra-only editing codec for HDV and AVCHD material: 8-bit 4:2:0 in 16x16 macroblocks,
progressive or as two interleaved fields.

## Sources

* Rung 1: FFmpeg `libavcodec/aic.c` (Konstantin Shishkov, LGPL-2.1-or-later), converted to C#; the
  quantiser matrix and the four scans copied exactly. Inverse transform: FFmpeg `simple_idct` through
  the package's `DvInverseDct`.
* No vendor specification. Header bytes 17..20 of written frames were taken from the Apple-written
  sample `aic_odd_dimensions.mov` (FFmpeg FATE sample; local comparison only, not committed).

## Frame

| Offset | Size | Meaning |
|---|---|---|
| 0 | 1 | version, must be 1 |
| 1 | 1 | header size less 2, must be 22 |
| 2 | 4 | frame size (big-endian), at most the packet length |
| 6 | 2+2 | width, height (big-endian); must match the stream |
| 10 | 2+2 | width, height again (not read) |
| 15 | 1 | quantiser |
| 16 | 1 | high nibble 3 = interlaced (two fields interleaved per macroblock) |
| 24 | 2 per slice | slice sizes in 4-byte words, little-endian |

Slices: `mb_width = ceil(w/16)`; the slice width is `mb_width / i` for the first `i` that divides
`mb_width` with a quotient of at most 32, else 16 (with `ceil(mb_width/16)` slices). Slice data starts
at the 4-byte aligned end of the size table. The last macroblock row is placed at `height - 16`
(chroma `(height+1)/2 - 8`) so that it overlaps the row above instead of running past the picture.

Each slice holds four bands — luma base (64 coefficients per macroblock), chroma base (32), luma
extension (192), chroma extension (96) — each led by a has-skips bit, a code-kind bit and 3 extra bits
for values, then (with skips) the same for skips. A code is exp-Golomb (more than 12 leading zeros
refused, as FFmpeg's `get_ue_golomb` refuses them) or unary (up to 31), followed by the extra bits; codes of 0x10000 or more are refused. With
skips, each macroblock's band is a list of (skip, value + 1) pairs in scan order; without, every
position carries a value. Progressive pictures read luma bands with the chroma scans, as FFmpeg's
`band | force_chroma` does. A value `v` is a sign-in-the-low-bit code: dequantised `((v+1)>>1) * quant * weight >> 4`,
negated when `v` is odd. Progressive blocks take the base band as the 4x4 top-left quarter; interlaced
luma uses the field scans and puts block rows alternately into the two fields. Every block is inverse
transformed and put with +128 and clamping.

## Encoder

Progressive only, quantiser 4 (every Apple sample examined uses 4; the quantiser doubles if a slice
would exceed the 16-bit word count). Forward DCT in doubles of `sample - 128`, rounded to the
dequantiser's grid; for every band and for values and skips separately the cheapest of the sixteen code
shapes is chosen. Header bytes 17..20 are `45 02 02 02` as in the progressive Apple sample; the width
and height are written twice. Lossy.

## Refused

* version not 1, header size not 22, frame size past the packet, picture size not the stream's;
* a slice size of zero or past the packet; a packet too short for four bytes a slice (checked before
  the planes are allocated);
* Golomb prefixes over 12 zeros, bands that overrun their macroblock;
* stream sizes above 8192 a side (the fields allow 65535; AIC is an HD capture codec).

## Verified

FFmpeg's decoder was corrected after release n9.1 (commit 0dbd789931, "avcodec/aic: fix coefficient
dequantization", November 2026, with new FATE references); this decoder follows the corrected one,
and the checks below ran against a build of FFmpeg's git master of 2026-12-19.

* FATE `aic_odd_dimensions.mov`: the first seven pictures give FFmpeg's committed framecrc checksums.
* `aic_odd_dimensions.mov` (20 pictures), `small_apple_intermediate_codec.mov` (15) and the
  interlaced 1440x1080 `Title-40_Percent_Speed.mov` (20, compared without the film's clean aperture):
  every picture identical to FFmpeg.
* Encoder output at 64x48, 49x33 and 560x32 in QuickTime: FFmpeg decodes it identically to this
  decoder. FFmpeg n9.1 and older disagree, by their dequantisation bug; the tests skip there.

## Unverified

* The meaning of header bytes 10..14 and 17..23 (FFmpeg reads only 15 and 16).
* Whether Apple's decoder accepts the encoder's per-band code choices (FFmpeg does).

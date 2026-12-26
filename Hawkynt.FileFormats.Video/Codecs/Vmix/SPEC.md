# vMix Video (VMX1)

Intra-only 8-bit 4:2:2 DCT codec written by vMix's free codec. Tag `VMX1` (AVI, QuickTime).

## Sources

* Rung 1: FFmpeg `libavcodec/vmixdec.c` (Paul B Mahol, LGPL-2.1-or-later), converted to C#; tables
  copied exactly. Inverse transform: FFmpeg `simple_idct` through the package's `DvInverseDct`.
* No vendor specification. The header bytes FFmpeg does not read were taken from the vMix samples
  `vmx1_lq.avi` and `vmx1_sq.avi` (local comparison only, not committed).

## Packet

| Bytes | Form 1 | Form 3 |
|---|---|---|
| 0 | `1` | `3` |
| 1 | quality index | DC shift (0..31) |
| 2 | slice count (vendor; not read) | `1` (vendor; not read) |
| 3 | — | quality index |
| 4 | — | slice count (vendor; not read) |

Payload offset = `2 + byte0`; any other `byte0` is refused. Quality is `Quality[min(index, 99)]`; the
factor of a coefficient is `Quant[...] * quality`. Then, for `ceil(height/16)` slices, a table of le32
DC slice sizes each followed by its bytes, then the same for AC. A size larger than the packet, or one
that runs past it, is refused.

Each slice is 16 rows: luma (width `w`) then U and V (width `w >> 1`), each as two rows of 8x8 blocks.
The DC and AC bitstreams (MSB first) are separate. Per block:

* DC: signed exp-Golomb delta (`0, -1, 1, -2, ...` mapped from `ue`), accumulated over the plane; a
  zero delta is followed by `ue` = how many following blocks repeat the DC without coding it.
* AC: 64 terms in zigzag order (term 0 included, then overwritten by DC); value `se`, dequantised as
  `(v * factor) >> 4` into a 16-bit coefficient; a zero value is followed by `ue` zero-run that skips
  further terms and continues into the next blocks.
* `coef[0] = (dc << shift) + (luma ? 1024 : 0)`, then `simple_idct` put (clamped to 0..255).
* Both readers byte-align after each plane. A slice that runs out of bits stops; FFmpeg ignores the
  error and so does this decoder (rows not reached stay zero here; in FFmpeg they are whatever the
  frame buffer held).

### Quantiser orientation

FFmpeg indexes `factors[]` with the IDCT-permuted position. The C IDCT uses no permutation; the x86-64
SSE2/AVX `simple_idct` FFmpeg picks by default uses the transposing permutation, so the two builds
decode the same packet differently (measured: `ffmpeg` vs `ffmpeg -cpuflags 0` give different pictures
for every vMix sample). This decoder follows the x86-64 build: a coefficient at natural position `p`
uses `Quant[transpose(p)]`. That is the MPEG-1/2 default intra matrix in its standard orientation (the
FFmpeg table is that matrix transposed, with 16 for 8 at DC), which is the likely vendor intent. With
the C reading the pictures differ by a few levels in textured areas.

## Encoder

Form 3, shift 3, quality index 99 (factor = `Quant`), header `03 03 01 63 <slices>` as the vendor's
newer files carry it. Forward DCT in doubles (`MpegForwardDct`), DC rounded `(c0 - offset) / 8`, AC
rounded `c * 16 / factor` and clamped to ±2047, runs as above. Lossy (about 40-45 dB on test
gradients). Odd widths are refused: FFmpeg decodes `w >> 1` chroma columns, so an odd width's last
chroma column would be undefined.

## Refused

* header form other than 1 or 3; DC shift above 31; packets of 7 bytes or fewer;
* slice tables that run past the packet;
* stream sizes above 16384 a side or 16 megasamples (taken for damage: empty slices make a tiny packet
  valid for any size); odd widths when encoding.

## Verified

* Real files `vmix.avi`, `vmx1_hq.avi`, `vmx1_lq.avi`, `vmx1_sq.avi` (forms 1 and 3): 30, 3, 2 and 2
  pictures, every one identical to FFmpeg n9.1 (x86-64 default build) at `yuv422p`.
* Encoder output muxed into AVI and decoded by FFmpeg n9.1: identical to this decoder's planes
  (test `FFmpegDecodesWhatTheEncoderWritesToTheSamePlanesAsThisDecoder`).

## Unverified

* Bytes 2 and 4 of form 3 and byte 2 of form 1 (slice count in every sample; not read by FFmpeg).
* Whether vMix's own decoder uses the x86-64 or the C quantiser orientation. FFmpeg's two builds
  disagree on every sample; this decoder follows the x86-64 one.

# Apple Pixlet (`pxlt`)

Apple's wavelet codec for Final Cut Pro: intra-only, 4:2:0, up to 15 bits, four-level 2D wavelet with
an adaptive Rice-style entropy code; luma stored on a square-root scale.

## Sources

* Rung 1: FFmpeg `libavcodec/pixlet.c` (Paul B Mahol, LGPL-2.1-or-later), converted to C#; the
  synthesis taps copied exactly.
* No vendor specification. The encoder's quantiser steps, adaptation rates and the header words FFmpeg
  skips were read from Apple-written samples (`aletrekpixhigh.mov`, `pixlet_rgb.mov`; local comparison
  only, not committed).

## Packet (mixed endianness, as FFmpeg reads it)

| Offset | Field |
|---|---|
| 0 | be32 packet size; more than 158 and at most the packet |
| 4 | le32 version (1 in every sample) |
| 8 | be32, 4 in every sample (not read) |
| 12 | be32, must be 1 |
| 16 | be32, 0 in every sample (not read) |
| 20, 24 | be32 width, height; coded size aligned to 32 |
| 28 | be32 levels, must be 4 |
| 32 | be32 depth, 8..15 (15 in every sample) |
| 36, 40 | be32 1000 and the luma plane's length in bytes in every sample (not read) |

Then three planes (chroma at half size), each: four be32 (h, v) gain pairs from the coarsest level to
the finest, nonzero (scale `10^6 * 2^32 / gain`, unsigned); a be32 FFmpeg skips; a be16 DC; the low
band's top row, left column and rest, three runs of one bit reader, then byte-aligned; twelve detail
bands, each `be32 a, b, c (step), d (rate), 0xDEADBEEF` followed by its own bit reader's data.

* Low band codes: unary up to 8 then a `min(log2((state>>8)+3), 14)`-bit remainder, or 16 raw bits;
  zero runs once the adaptation state falls under 64, with FFmpeg's run-width formula.
* Detail bands: the same scheme with a unary limit `25 - nbits` (from `max(|a|, b)`), raw escape of
  `nbits` bits, value `(n odd ? -1 : 1) * (c * ceil(n/2) + c/2)`; long runs as 1+8 or 1+16 bits.
* Low-band prediction: running sums down each column and along each row in 16-bit arithmetic.
* Synthesis per level: rows with the v gain, then columns with the h gain, FFmpeg's taps over mirrored
  half-lines (the mirror filled in FFmpeg's assignment order), products `(value >> 32) * scale >> 32`
  in 64-bit unsigned arithmetic, clipped to 16 bits.
* Output: luma `<= 0 -> 0, > max -> 65535, else i*i*65535/max/max`; chroma `clip(2^(depth-1) + s) <<
  (16 - depth)`. 16-bit 4:2:0, full range, cropped.

FFmpeg's synthesis scratch row persists between calls: a half-line of one sample (chroma of a coded
size of 32) reads two values left there by the previous call. This decoder keeps the same scratch row.

## Encoder

Depth 15, every gain 707107 (DC gain one), Apple's "high" steps `91 91 126 174 174 242 335 335 464 644
644 892` and rates `105..215` step 10. Analysis is the exact inverse of the decoder's synthesis matrix,
mirrored edges included, solved per line length by banded LU with partial pivoting; detail coefficients
are rounded to the nearest reconstruction level, the low band to integers and predicted as the decoder
expects. The entropy coder runs the decoder's state machine forwards. Luma is mapped through the
inverse of the decoder's square table. Lossy. Pictures of 32 samples or fewer in either direction are
refused (the decoder's 1-sample chroma half-lines read stale scratch values that no encoder can plan
for).

## Refused

* packet size outside its bounds, word 3 not 1, levels not 4, depth outside 8..15, zero gains, wrong
  band magic, `a == INT32_MIN`, escapes wider than 16 bits, runs past a band, code widths out of
  range, a plane with nothing after its low band;
* pictures above 16384 a side or 16 megasamples (zero runs make a small packet valid for any size).

## Verified

* FATE `pixlet_rgb.mov`: FFmpeg's committed framecrc checksum.
* `pixlet_rgb.mov` and the Apple films `aletrekpixhigh.mov` and `aletrekpixlow.mov` (80 pictures
  each): identical to FFmpeg n9.1 at `yuv420p16le`.
* Encoder output at 64x48, 37x45 and 100x70: FFmpeg decodes it identically to this decoder.

## Unverified

* The meaning of the skipped header words, including the per-plane word the encoder writes as 0.
* Apple's own decoder on the encoder's output.

# Toponoky (LCKK) — specification

Tracking: [#1547](https://github.com/Hawkynt/PNGCrushCS/issues/1547).
Status: decoded in every mode (`ToponokyVideoDecoder`), encoded on both lossless paths (`ToponokyVideoEncoder`). Packets and stream format written here are byte-for-byte what the vendor codec writes for the same picture.

## Sources and provenance

- Vendor codec `toponoky.dll`, "Toponoky Lossless Codec v1.0 beta" by Dmitriy Kovalev, VideoSoft.org, 2006-12-19, 770,048 bytes, SHA-256 `d8d84327bb48d2ca984e24e30b52231bb23a35bd689917c37d98171ac4d38803` (most of its size is dialog bitmaps; the codec has no large stored tables). Distributed as a VfW installer from the [vendor's download page](https://videosoft.org/codecs/toponoky/); identity and FourCC from [MultimediaWiki](https://wiki.multimedia.cx/index.php/Toponoky). No source is published and no licence permits taking the code.
- Rung 2 of the sourcing ladder: the DLL was analysed statically to write this specification and a reference model. No decompiler output, identifiers or code structure were carried into the implementation; it was written from the prose below. The same DLL, run under Wine 11.23 through a minimal VfW host that calls `DriverProc` directly, was the oracle for everything stated here.

## Stream

- AVI/VfW. Input and output are uncompressed 24-bit BI_RGB only (bottom-up DIB, B,G,R, rows padded to four bytes). The codec refuses RGB32, RGB16 and YUY2.
- Intra-only: every frame is a key frame and is coded on its own.
- The compressed stream format is 202 bytes: a BITMAPINFOHEADER (`biSize = 202`, width, height, `biPlanes = 1`, `biBitCount = 24`, `biCompression = 'LCKK'`, all other fields 0), two version bytes `00 01` (not checked), the configuration record below at offset 42, and zeros to offset 202.
- Configuration record, five little-endian u32:

| field | lossless | lossy |
| --- | --- | --- |
| `lossy` | 0 | 1 |
| `speed` | 1 fast, 0 slow | 1 |
| `resample` | 0 | 1 = halve chroma horizontally |
| `qY` (luma step) | 1 | quality 0/1/2 gives 1/3/5, any other quality 1 |
| `qC` (chroma step) | 1 | quality 0/1/2 gives 3/5/7, any other quality 1 |

  The vendor encoder takes these from its registry settings (`HKCU\Software\VideoSoft.org\Toponoky`: `CompressionType` 0, `LosslessSpeed` 1, `LossyQuality` 0, `LossyResample` 0 by default). The decoder takes them from the stream format alone. (lossy 0, speed 1) is fast lossless, (0, 0) slow lossless, (1, 1) lossy; for any other combination the vendor selects no coder.

## Packet and bit writer

A packet is a sequence of 32-bit little-endian words from one MSB-first bit writer with a 64-bit accumulator and a count `n` (0..31) of pending bits. `put(k, v)` (k ≤ 32) shifts `v` in; when `n` reaches 32, the top 32 pending bits are emitted as one word. At the end of the frame the pending bits, left-aligned, are emitted as one word (a zero word when `n = 0`). The reported packet size is four bytes more than that: the vendor counts a final word it never writes and leaves whatever the caller's buffer held. This implementation writes zeros there and reads past the end of a packet as zeros for two words.

There is no header or marker in the payload:

    fast lossless : residuals(Y) residuals(U) residuals(V)
    slow lossless : modes(Y) residuals(Y) modes(U) residuals(U) modes(V) residuals(V)
    lossy         : residuals(Y) residuals(Cb) residuals(Cr)

## Colour transforms

`/` is integer division truncating toward zero. Planes are walked in DIB memory order (bottom row first), index `row * W + x`.

**Lossless** (reversible, JPEG 2000 RCT): `Y = G + ((B-G) + (R-G)) / 4`, `U = R - G`, `V = B - G`. Inverse, bytes taken mod 256: `G = Y - (U + V) / 4`, `R = U + G`, `B = V + G`.

**Lossy**, IEEE double arithmetic in exactly this order (the vendor's x87 runs at 53-bit precision; .NET doubles reproduce its decodes exactly):

    Y  = (G*0.587 + R*0.299) + B*0.114
    Cb = B*0.5 - (G*0.33126 + R*0.16875)
    Cr = (R*0.5 - G*0.41869) - B*0.08131
    stored as rnd(v) = trunc(v + (v < 0 ? -0.5 : 0.5))

    B = clamp(cb*1.772 + y);  G = clamp((y - cb*0.344) - cr*0.714);  R = clamp(cr*1.402 + y)
    clamp(v) = v > 255 ? 255 : v < 0 ? 0 : trunc(v + 0.5)

*Without resampling* the vendor ignores the DIB row padding: the encoder reads `W*H` triplets as one run from the start of the buffer, and the decoder writes them back the same way and leaves the last `H * (stride - 3W)` bytes of its output untouched (zero in a fresh buffer). When `3W` is not a multiple of four the padding bytes are coded as pixels and the picture appears sheared. This decoder builds the same output buffer and reads the picture out of it with the stride, so what it returns is exactly what the vendor's 24-bit output shows.

*With resampling* rows honour the stride. Each pixel pair gives two luma samples and one chroma pair, `Cb = rnd((Cb1 + Cb0) / 2.0)`, likewise `Cr`; the second pixel's luma is summed as `(R*0.299 + B*0.114) + G*0.587`. An odd last pixel keeps its own chroma, luma summed as `(B*0.114 + G*0.587) + R*0.299`. Chroma width is `ceil(W/2)`. The inverse uses `cb*1.772`, `cb*0.344`, `cr*0.714`, `cr*1.402` computed once per pair: `B = y + cbt`, `G = (y - cb3) - cr7`, `R = cr14 + y` (an odd last pixel uses the formulas above).

## Prediction

a = left, b = up, c = up-left, d = up-right; `MED(a,b,c)` is `a+b-c` clamped to `[min(a,b), max(a,b)]`. First sample: predicted 0; rest of row 0: left; rest of column 0: up.

**Fast lossless**: MED elsewhere.

**Lossy**: the same scan on reconstructed values, quantised: `k = (s - p) / q` is coded and `s := q*k + p`, unclamped (q is `qY` for luma, `qC` for chroma).

**Slow lossless**: `BX = (W-2) >> 2`, `BY = (H-1) >> 2` blocks of 4x4, block (i, j) covering columns `1+4i..4+4i` and rows `1+4j..4+4j`; right margin `RM = W - 4BX - 1` columns, bottom margin `BM = H - 4BY - 1` rows. After row 0 and column 0: the right margin (rows ≥ 1) uses up, the bottom margin (columns 1..W-RM-1) uses left, the interior uses its block's predictor:

| m | prediction | m | prediction |
|---|---|---|---|
| 0 | MED(a,b,c) | 11 | (a + 5b + c + d)/8 |
| 1 | (a+b)/2 | 12 | (a + 5d + b + c)/8 |
| 2 | (a+d)/2 | 13 | median(a, d, a+d-c) |
| 3 | (a+3b)/4 | 14 | b |
| 4 | (a+3d)/4 | 15 | (a + 3b + 2(d+c))/8 |
| 5 | (c + 3(a+b) + d)/8 | 16 | (a + 2(c+2b) + d)/8 |
| 6 | (a + 3(b+c) + d)/8 | 17 | (d + 3c + 2(a+b))/8 |
| 7 | (a + 3(b+d) + c)/8 | 18 | (d + 3b + 2(a+c))/8 |
| 8 | (5c + b + 2a)/8 | 19 | (c + 3b + 2(a+d))/8 |
| 9 | (5a + d + 2b)/8 | 20 | (c + 2(a+2b) + d)/8 |
| 10 | (5b + c + 2d)/8 | 21 | (d + 3a + 2(b+c))/8 |

The vendor encoder picks, per block, the first predictor with the least sum of absolute errors, preferring a later equal one that has been used more often in this plane.

**Predictor table** (per plane, before its residuals): segments, each 22 eight-bit counts followed by the segment's indices through a carry-less 32-bit range coder whose bytes go through the bit writer as `put(8, byte)`. Encoder: `low = 0`, `range = 0xFFFFFFFF`; per symbol `range /= total`, `low += range * cum(sym)`, `range *= freq(sym)`, then loop: if `((low + range) ^ low) >= 2^24`, stop when `range >= 2^16`, else set `range = -low & 0xFFFF`; output `low >> 24`, shift `low` and `range` left by 8. After each symbol its frequency and the total drop by one. Four bytes of `low` (most significant first) end a segment. The decoder starts with four bytes in `code`, finds the symbol whose interval holds `(code - low) / range` and renormalises the same way, shifting a byte into `code`. (All arithmetic mod 2^32.) A segment closes before a predictor whose count would pass 255. The final segment is always written, empty when there are no blocks.

## Residual coder

A plane of `N` samples is cut into blocks of `trunc(N*0.2 + 0.5)` samples (the last holding the remainder). Per block: `put(10, max |r|)`, the magnitudes, then one sign bit (1 = negative) per non-zero residual. `nb(x) = ceil(log2 x)`.

**Magnitudes** (three levels): nothing if the maximum is 0; flags if it is 1. Otherwise find the split `s`: from the smallest occupied bin, walk the occupied bins tracking the smallest and largest count, stop where largest/smallest exceeds 3.0, and back up over empty bins. Write `put(nb(max+1), s-1)`. If `s = max+1`, code all values in alphabet `max+1`. Else flags (value ≥ s), the low values in alphabet `s`, and the high values minus `s` recursively with the histogram shifted down by `s`; at the third level the high part is packed in alphabet `max-s+1`, or omitted when that is 1. Alphabet 1 is nothing, 2 is flags, larger is mixed radix.

**Flags** (`n` flags): `n < 6` raw bits. Else the majority bit, then a 3-bit class: no minority gives class 0 and `put(nb(n+1), 0)`; a minority fraction of 0.44 or more is class 7, raw bits; otherwise class `floor(fraction / (0.44/7))`, then `put(nb(n+1), L)` with `L` the length without trailing majority flags, then run symbols over `f[0..L-1]`: symbol `j < m` is `j` majority flags and one minority flag, symbol `m` is `m` majority flags. The run codes, symbol 0 to m:

    class 0 (m=16)  10000 10001 10010 10011 10100 10101 10110 10111 11000 11001 11010 11011 11100 11101 11110 11111 0
    class 1 (m=7)   011 0000 0001 0010 0011 0100 0101 1
    class 2 (m=5)   001 010 011 0000 0001 1
    class 3 (m=3)   01 000 001 1
    class 4 (m=3)   01 000 001 1
    class 5 (m=2)   00 01 1
    class 6 (m=2)   1 01 00

(The vendor builds these at start-up as Huffman codes of `P[j] = q^j p`, `P[m] = q^m`, `p = (2i+1)(0.44/7)/2`, `m = min(16, ceil(log 0.5 / log q))`.)

**Mixed radix** (alphabet M, 2..512): `L = log(M)/ln 2`; `k` symbols per group of `b = ceil(L*k)` bits, `k` the smallest of 2..floor(32/L) whose waste `ceil(L*k) - L*k` is strictly below `nb(M) - L`, else 1. Groups are taken from the end of the list, the earliest value of a group being its least significant digit; a remainder of `r` values (the list's first) goes in `ceil(L*r)` bits. The (k, b) pairs with k > 1, M:k/b:

    3:17/27 5:3/7 6:5/13 7:11/31 9:5/16 10:3/10 11:2/7 12:5/18 13:7/26 14:6/23 17:7/29 18:5/21 19:4/17
    20:3/13 21:5/22 22:2/9 23:7/32 24:5/23 25:3/14 26:4/19 27:5/24 28:6/29 33-35:6/31 36:5/26 37-38:4/21
    39-40:3/16 41-42:5/27 43-45:2/11 46-48:5/28 49-50:3/17 51-53:4/23 54-55:5/29 65-73:5/31 74-76:4/25
    77-80:3/19 81-84:5/32 85-90:2/13 91-101:3/20 102-107:4/27 129-152:4/29 153-161:3/22 162-181:2/15
    182-203:3/23 204-215:4/31 257-322:3/25 323-362:2/17 363-406:3/26

## What is refused

- Width or height not positive; more than 2^24 pixels (refused before allocating).
- Any plane of two samples or fewer (1x1, 2x1, 1x2, and 3x1 with resampled chroma): the block length is zero and the vendor encoder divides by it. Slow lossless one pixel wide: the vendor's block count wraps and it crashes. Neither vendor encoder can produce such a stream.
- A stream format shorter than 62 bytes (no configuration record); configuration values other than 0/1 for the three switches, lossy with speed 0, lossy steps outside 1 to 255.
- A block maximum above 511, a split above the maximum, a flag run or predictor table that overruns its count, a packed group or value outside its alphabet, a collapsed range, a packet that ends more than two words before the frame does.

## Differences from the vendor decoder

- **Slow lossless without blocks** (`BX*BY = 0`: width below 6 or height below 5): the vendor decoder skips the empty predictor table its own encoder wrote (22 + 4 bytes per plane) and decodes garbage, so the vendor cannot round-trip such frames. This decoder reads the table and returns the original picture.
- Top-down (negative-height) streams are decoded with their rows in that order; the vendor's behaviour for them was not observed. The encoder writes bottom-up streams only.

## Encoder scope

Both lossless paths are written: fast lossless, the vendor's default, and slow lossless when the target `LCKK` stream format already carries the slow configuration (a remux or re-encode of a slow stream). The lossy paths are decoded but not written; they would add loss to a lossless pipeline, and a lossy target configuration is written fast lossless.

## Verification

- Inputs: 29 synthetic pictures and clips (flat, ramps, noise, smooth gradients with noise of amplitude 1 to 90, piecewise-flat blocks, saturated checkerboards; 2x2 and 3x1 up to 320x240, 7x200 and 160x3, odd widths, row padding filled with noise in two cases, three multi-frame clips), run in nine configurations: fast and slow lossless, lossy quality 0, 1 and 2 with and without resampling, and quality 3 (steps 1 and 1).
- Encoder: all 34 fast lossless frames byte-identical to the vendor's packets, and the stream format identical. SHA-256 of eleven of them (3x1, 1x9, 16x8 flat and noise, 33x17, 31x13, 27x19, 7x200, 100x80, a clip's third frame, 320x240) and of the stream format are pinned in `ToponokyVideoCodecTests`. Slow lossless: all 33 frames byte-identical to the vendor's packets; SHA-256 of eleven (3x1, 16x8 flat and noise, 15x7, 33x17, 31x13, 27x19, 7x200, 100x80, a clip's third frame, 320x240) are pinned, and the two committed vendor slow packets (6x5, 15x7) are reproduced byte for byte.
- Decoder: all 299 vendor packets of all nine configurations decoded to the vendor decoder's output pixel for pixel, apart from the slow lossless frames without blocks, which decode to the source picture (see above). Nine small vendor packets (slow lossless 6x5 and 15x7, lossy quality 0/1/2/3, resampled quality 0/1/2, odd widths among them) are committed with the SHA-256 of the vendor's decode, plus the slow lossless 3x5 packet the vendor decoder cannot read.
- Not verified: real Toponoky clips (none were found), pictures larger than 320x240, top-down input, and the vendor decoder on damaged packets.

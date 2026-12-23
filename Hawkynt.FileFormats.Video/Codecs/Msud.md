# MSU Lossless Video Codec (MSUD), 0.6.0 bitstream

Issue [#1469](https://github.com/Hawkynt/PNGCrushCS/issues/1469). This is the specification the
decoder and encoder in `MsudVideoDecoder.cs`, `MsudVideoEncoder.cs` and `Codecs/Msud/` are written
from.

## Sources

- **Rung 2, vendor binary.** `MSUlvc06.dll` ("MSU Lossless Video Codec v0.6.0", 274,432 bytes, MD5
  `fbe8e5eec22d0d656eb077f7f9cb29ce`, from `samples.ffmpeg.org/V-codecs/msud/`). Read by static
  analysis (Ghidra's headless analyzer) to write this document; no code, identifier or layout of it
  was carried over. The numeric tables below (context quantiser thresholds, probability-update
  rule, initial probabilities) are copied as constants. The same DLL, unpatched, was run under Wine
  through a Video for Windows `ICDecompress`/`ICCompress` host as a black-box oracle.
- **Real file.** `msud.avi` from the same directory (MD5 `371c8feeebee42ef5799495db65b68c4`,
  480x256, 274 pictures, 3 key frames, written by the 0.6.0 encoder). Used locally only.
- The vendor page (compression.ru/video/ls-codec) and MultimediaWiki describe the codec's options
  (YUV conversion, denoising, interlace, one or two reference frames) but no syntax.

## Container mapping

FourCC `MSUD` in AVI (and carried as such in Matroska `V_MS/VFW/FOURCC` and QuickTime). The
`BITMAPINFOHEADER` is 44 bytes; `biBitCount` is 24 whatever the coded layout. The byte at offset 40
(the first byte after the 40-byte header) is the **coding mode**:

| Mode | Coded picture | Status here |
| --- | --- | --- |
| 12 | 4:2:0 planar YUV (YV12 order of planes: Y, then the plane stored first, then the second) | decoded and encoded |
| 13 | as 12, interlaced: the picture is coded as one of twice the width and half the height (each pair of lines side by side), chroma likewise | decoded and encoded |
| 5, 8 | YUY2 (8 interlaced) | refused by name |
| 6, 9 | RGB24 (9 interlaced) | refused by name |
| 7, 10 | RGB32 (10 interlaced) | refused by name |
| 1, 2 | uncompressed YUY2 / UYVY copies | refused by name |

The 0.6.0 encoder writes mode 12 (or 13 with its "Interlaced" option) unless its registry option
`Method` is 11; the RGB and YUY2 modes have their own prediction functions that this implementation
does not reproduce. Mode 12 is a 4:2:0 conversion of the source, so "lossless" holds for 4:2:0
input only; that is the vendor's design.

The key-frame flag is not in the bitstream: the vendor decides intra versus predicted from the
container's key-frame flag (`ICDECOMPRESS_NOTKEYFRAME`). Width and height come from the header.

## Mode 12 picture

Planes: Y (W x H), then two chroma planes of (W/2) x (H/2) (integer division). The vendor's YV12
output puts the planes in bitstream order; the first chroma plane is the one YV12 places second
(V), so in Cb/Cr terms the bitstream order is Y, Cr, Cb. Decoding hands out Y, Cb, Cr.

### Key frame

```
byte    model          0 or 2: the binary context coder below; 1: an older frequency coder (refused)
bytes   plane Y        coded residuals, length implied (see "plane length")
bytes   plane C1       residuals of the first chroma plane
bytes   plane C2       residuals of the second chroma plane
```

Residuals are against a spatial predictor, per plane of width w, height h (byte arithmetic, mod 256):

- (0,0): residual is the sample.
- first row, x > 0: predictor is the left sample.
- first column, y > 0: predictor is the sample above.
- elsewhere: the LOCO-I median of left `a`, above `b` and above-left `c`: with `g = (a + b - c) mod 256`,
  if `a < b`: `g > b ? b : max(a, g)`... precisely: if `a < b` then (`g <= b` ? (`a < g` ? g : a) : b),
  else (`g <= a` ? (`b < g` ? g : b) : a). All comparisons on unsigned bytes.

Y is coded with a fresh "luma" context model. The two chroma planes share one "chroma" model that is
fresh before C1 and carries its adapted state into C2.

### Predicted frame

```
bytes   split map      frequency coder, ceil(MBs/8) symbols
bytes   block data     frequency coder, 3 symbols per block
bytes   plane Y        residuals (luma model, persistent)
bytes   plane C1       residuals (chroma model #1, persistent)
bytes   plane C2       residuals (chroma model #2, persistent)
```

Macroblocks are 16x16, `ceil(W/16) * ceil(H/16)` of them in raster order. Bit `k & 7` of split-map
symbol `k >> 3` is macroblock `k`'s split flag. A split macroblock has four 8x8 blocks (top-left,
top-right, bottom-left, bottom-right), otherwise one block. The block data is all reference
indices first (one byte per block, macroblock by macroblock), then all vectors (an x byte and a y
byte per block, same order). Every value is a signed byte; nothing is predicted.

A fresh pair of frequency models is used for each of the two symbol runs (see the coder below).

The three residual models are reset at every key frame and adapt across all predicted frames until
the next one (unlike the key frame's, the two chroma planes have their own model each).

Prediction works on 8x8 luma and 4x4 chroma blocks in raster order of 8x8 luma blocks. For the luma
block at (x, y) belonging to block `b` with vector `(mx, my)` and index `r`:

- Reference `r >> 2` is 0 for the picture decoded last, 1 for the picture that was "picture decoded
  last" when the previous predicted frame was decoded (so after a key frame it is not the picture
  before the key frame). Before any predicted frame the vendor's buffer is undefined; it is taken as
  the last picture here.
- Phase `r & 3` selects one of four planes derived from the reference plane P (w x h):
  0 = P; 1 = horizontal half `(P[x] + P[x+1]) >> 1`; 2 = vertical half `(P[y] + P[y+1]) >> 1`;
  3 = centre `(P[x,y] + P[x+1,y] + P[x,y+1] + P[x+1,y+1]) >> 2`. In the last column the horizontal
  half is P and the centre equals the vertical half; in the last row the vertical half is P and the
  centre equals the horizontal half; at the corner all are P.
- Each phase plane is extended by 48 samples on every side by replicating its edge samples.
- Luma prediction is the 8x8 block of the phase plane at (x + mx, y + my); chroma prediction is the
  4x4 block of the chroma phase plane (same phase, same reference) at (x/2 + mx/2, y/2 + my/2), the
  halves truncated toward zero.
- The output sample is prediction + residual (mod 256); residual planes have no spatial prediction.

Width and height must be multiples of 8 for predicted frames (the vendor encoder faults on other
sizes and its decoder walks whole 8x8 blocks). Vectors must keep the block inside the 48-sample
extension; the vendor reads foreign memory otherwise, so such a vector is refused here.

## Binary context coder (residual planes)

Range decoder: 32-bit `low`, `range`, `code`. Start: `low = 0`, `range = 0xFFFFFFFF`, `code` = the
first five bytes big-endian (the first byte falls off the top). For a bit with 8-bit probability `p`:
`r = (p * range) >> 8` (64-bit product). If `(code - low) mod 2^32 < r + 1` the bit is **1**:
`low += 1`, `range = r - 1`, `p = up[p]`; otherwise **0**: `low += r + 1`, `range -= r + 1`,
`p = down[p]`. Then while `range < 2^24`: `code = code << 8 | next byte`, `low <<= 8`,
`range <<= 8` (all mod 2^32). The plane's length is five bytes plus one per such shift.

`up[i] = i + 1 + (255 - i) / 21`, `down[i] = i - i / 21 - 1` (integer division, mod 256), then
`up[255] = 255`, `down[0] = down[1] = 1`.

The encoder is the matching carry-propagating range encoder (a 33-bit low with a cached byte), and
flushes with five byte shifts.

### Residual binarisation

Residual `v` (signed byte, magnitude `m`):

1. bit Z in table T0: 1 if m != 0.
2. if m != 0: bit S in T1: 1 if v > 0 (positive). Let `s = 0` for positive, 1 for negative.
3. bit in T2: 1 if m > 1.
4. if m > 1: bit in T3: 1 if m > 2.
5. if m > 2: `u = m - 2`, `k = floor(log2 u)` (0..6). Unary: k zeros in T4, then a 1 unless k = 6.
   Then the k bits below the leading one of u, most significant first, each coded **inverted**
   (bit 1 means a 0 bit of u) in T5.

Magnitudes thus run to 129; the decoder stores `sign * m` as a byte.

### Contexts

Neighbour residuals (as signed values) feed small quantisers. Seven running values are kept:
`L` (previous residual, kept as a full integer, not wrapped), `L2` (the one before), `U`, `UL`,
`UR` (row above), `UU`, `UUR` (two rows above). All start at 0 and carry across rows. After
coding residual `i` of a plane of width w (all values read as signed bytes):

```
if i >= w:   UL = U; U = UR; UR = res[i + 2 - w]
             if i >= 2w: UU = UUR; UUR = res[i + 2 - 2w]
L2 = L; L = this residual
```

(The window lags at row starts and wraps across rows; that is how the vendor does it.)

`Q(s, t, v)` is quantiser t (0..15) of set s (0..1) applied to v; t < 6 exist only in set 0.
A quantiser has a centre c and ascending thresholds th[0..n-1]. With `d = v - c` (set 1 negates c
for t >= 6): if n = 0 the result is `d != 0`; otherwise if `d <= -th[0]` then `d = -d` and the
result is offset by n; the result is the offset plus the first i with `d < th[i]`, or n if none.
The vendor tabulates Q over v in -128..127; v of +-128/129 index a neighbouring entry of that
table, which this implementation reproduces by laying the tables out the same way.

Context indices (`q` = Q of the given set):

- T0 (4096 entries): `((((q0(L)*8 + q1(U))*4 + q2(UL))*4 + q2(UR))*4 + q2(UU)`
- T1 (131072): `((((q3(L)*16 + q4(U))*8 + q5(UL))*8 + q5(UR))*8) + q5(UU)`
- T2 (8192): `(((((q6(L)*8 + q7(U))*4 + q8(UL))*4 + q8(UR))*4 + q8(L2))*2) + s`
- T3 (4096): `((((q9(L) + q10(U)*8)*4 + q11(UL))*4 + q11(UR))*2) + s`
- T4 (1536): `((q12(L) + q13(U)*8)*2 + s)*6 + j` for the j-th unary bit
- T5 (12288): `s*8 + (q14(L) + q15(U)*8)*96 - 16 + k*16 + j` for the j-th mantissa bit

q0..q5 use set 0; q6..q15 use set s. Initial probabilities: T0..T3 128, T4 180, T5 170.

Quantiser tables (centre; thresholds), luma model ("G"):

```
 0: 0; 1 3        1: 0; 1 3        2: 0; -          3: 0; 1 2 3 5 17   4: 0; 1 2 3 6    5: 0; 2
 6: 2; 1 2        7: 0; 2 4        8: 0; 3          9: 2; 1 2 5       10: 0; 3 5       11: 0; 3
12: 3; 1 4 9     13: 3; 1 4 9     14: 5; 1 2 8     15: 5; 1 3 7 11 52
```

Chroma model ("U"), used for the chroma planes of modes 12 and 13:

```
 0: 0; 1 2        1: 0; 1 2 3      2: 0; -          3: 0; 1 2        4: 0; 1 2 10 20 32  5: 0; 1
 6: 0; 1 2 3      7: 0; 1 2 3      8: 0; 2          9: 3; 1         10: 2; 1 2 4 6 70  11: 0; 3
12: 0; 4         13: 0; 1 4 6 10  14: 5; 1         15: 0; 1 5 8 12
```

(A third table, "R", serves the RGB modes' chroma and is not used here.)

## Frequency coder (block data)

Same range-coder state, but `code` is bytes 1..4 of the run (byte 0 is skipped) and decoding
resumes after byte 4. Two adaptive models of 256 symbols; the model is chosen by the previous
symbol of the run (model A if it was 0 or there was none, else model B). Each model starts with all
counts 0 and total 256; a symbol's frequency is count + 1. Decoding: `t = floor((code - low) * total
/ range)` (64-bit), symbol k is the first whose cumulative frequency up to and including it exceeds
t; with `cum` the cumulative frequency below k and `a = floor(cum * range / total)`:
`low += 1 + a`, `range = floor((cum + f + 1) * range / total) - (a + 1)`, normalise as above. Then
count[k] += 32 and total += 32; if that would exceed 65536 every count is halved and the total
recomputed as 256 + sum of counts. The run's length is five bytes plus one per shift.

## Refused, and why

- Model byte 1: a frequency-based residual coder whose tables are initialised with floating-point
  exponentials; not reproduced (the 0.6.0 encoder writes it only when its registry option
  `ModelNumber` is 1).
- Modes 1, 2, 5-10: separate coding paths for YUY2/UYVY copies, YUY2 and RGB24/32 (with the "R"
  chroma table); not reproduced. The vendor encoder emits them only with registry configuration.
- Predicted frames at sizes that are not multiples of 8, vectors reaching beyond the 48-sample
  extension, odd picture sizes, and for mode 13 heights that are not multiples of 4.
- A residual of -129 in a context window, which would index the vendor's quantiser memory one byte
  before its tables; no stream the vendor encoder writes contains one.

## Verification

- Decoder: all 274 pictures of `msud.avi` equal the vendor DLL's YV12 output byte for byte.
- Encoder: pictures written here (key and predicted frames, modes 12 and 13, several sizes) are
  decoded by the vendor DLL back to the input planes exactly; captured hashes are in the tests.

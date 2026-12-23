# VSS Wavelet Video Codec (VSSW)

Issue [#1504](https://github.com/Hawkynt/PNGCrushCS/issues/1504). A recovered bitstream specification of the
FourCC `VSSW` produced by the Video for Windows driver `vsswlt.dll` ("VSS Wavelet Video Codec", driver
version 20021217, ICM version 0x104). No vendor document exists; all names below are ours.

## Sources and rung

- Static analysis of `vsswlt.dll` (MD5 8f2451dcffc9b395119c0a759299ba76, 167,936 bytes) — rung 2. The
  layout, coefficient scan, context rules, filters, step formula and colour matrix below were written
  down from that analysis first and implemented from this text only; no code was carried over. Numeric
  constants (filter taps, scale factors, the single-precision 0.1 and square-root-of-two values, colour
  coefficients) are copied exactly.
- The same driver run as a black box under Wine in a small ICDecompress host: it decoded the two real
  sample films and every stream written by `VsswVideoEncoder`; the driver itself is never committed.
- Samples: `wlt-1000.avi` and `wlt-2000.avi` from [samples.ffmpeg.org/V-codecs/VSSW](https://samples.ffmpeg.org/V-codecs/VSSW/)
  (640x480, 300 intra frames each). They are not committed; `VsswRealSampleOracleTests` (explicit,
  `VSSW_SAMPLES`) compares this decoder with the SHA-256 of the driver's BGR24 output for every frame.

## Verification

- Decoder: both sample films, all 300 frames each, equal the driver's BGR24 output byte for byte
  (SHA-256 of all frames, rows bottom-up as the driver writes them:
  wlt-1000 `d3e86f76c32e3ff59e7a8e4ea970d3bc881530e57f19d334eae40b159b04a1c8`,
  wlt-2000 `bf900f693dae8628b14d865b137982596845a4ac7b72f0b720803f8556d8c88a`).
  The films use filters 0x62/0x36 and dequantisers 0/1.
- Encoder: streams written by `VsswVideoEncoder` (48x48, 64x48, 320x240 and 640x480, three
  synthetic pictures each, plus the committed 64x48 vector) are decoded by the driver to exactly the
  pictures this decoder produces; `VsswVideoCodecTests` pins the vector's packet and the hash of the
  driver's picture.
- Filters 0x1A, 0x61, 0x35 and 0x63, dequantisers 2 and 3 and escape magnitudes were checked during
  the analysis by having the driver decode streams written to exercise them (all identical to this
  specification's reconstruction); the sample films do not use them.

## Refused or not implemented

- Mode byte 0x12 (the older alternative plane coder, §9): refused by name. The vendor encoder never
  writes it and neither sample uses it.
- Sides that are not multiples of 16: the driver produces no output format for them.
- Encoder: sides of 16 or 32 pixels (see §7.7) and sides below 48 or above 2048.

## Unverified

- §9 (mode 0x12) is described from structure only.
- §7.7: for planes whose coarsest band is one sample wide or high, the driver reads values the stream
  does not determine; this decoder substitutes the defined neighbour and so may differ there.
- Output formats other than BGR24 that the driver offers.

## 1. Stream level

* Stream format (`strf`): a plain 40-byte BITMAPINFOHEADER, `biCompression = 'VSSW'`,
  `biBitCount = 24`, `biSizeImage = W*H*3*?` (not used). No extradata.
* Decoder accepts an input format when `biCompression == 'VSSW'` and `W % 4 == 0`,
  `|H| % 4 == 0`. The only output formats it will produce, however, require
  `W % 16 == 0`, `H % 16 == 0`, `H > 0` (the same rule as for encoder input, §11.1), so in
  practice frame dimensions are multiples of 16.
* Every frame is independently decodable (intra only). There is no inter prediction,
  no frame-to-frame state in the decoder, and the encoder flags every frame as a key frame
  (AVIIF_KEYFRAME, 0x10). The `ICDECOMPRESS_NOTKEYFRAME` flag is ignored.
* A frame is three plane records written back to back, in this order:
  1. luma `Y`, size `W x H`
  2. chroma `U` (Cb), size `W/2 x H/2`
  3. chroma `V` (Cr), size `W/2 x H/2`

  Each plane record is self-delimiting (its length is the number of bytes its decoder
  consumes, §3.4). Bytes after the third record are ignored.

## 2. Plane record

```
offset size  field
0      1     mode       bits 0..4: 0x13 normally (encoder default); the whole byte == 0x12
                        selects the alternative plane coder (§9).
                        bits 5..7: nonzero selects "escape magnitude" coding for the
                        coarsest level (§5.3).
1      1     quant      quality index q (0..255), see §6.1
2      1     filter     wavelet id: 0x1A (26), 0x61 (97), 0x62 (98), 0x63 (99),
                        0x35 (53), 0x36 (54). Anything else: decoder throws, frame fails.
3      1     qtype      dequantiser type 0..3 (§6.2). >3 is undefined.
4      2     dc         signed 16-bit little-endian offset added to every sample (§8)
6      3     rc_init    first three bytes of the range-coder stream (§3)
9      ...   range-coder payload
```

For mode 0x12 the 6-byte header is the same, the payload is different (§9).

## 3. Binary range decoder

### 3.1 State
Three unsigned 32-bit registers `hi`, `lo`, `code` and a byte reader positioned in the
plane record.

Initialisation: `code = b0<<16 | b1<<8 | b2` (the three `rc_init` bytes), `hi = 0x1000000`,
`lo = 0`.

### 3.2 Adaptive bit context
A context is a pair of 8-bit counters `(n0, n1)`, both initialised to 1.

Decoding one bit with context `c`:
```
if 129*c.n0 + 128*c.n1 > 16383:            # i.e. 128*(n0+n1) + n0 > 0x3FFF
    c.n0 = c.n0 - (c.n0 >> 1)              # halve, rounding up
    c.n1 = c.n1 - (c.n1 >> 1)
p     = PROB[c.n0 + c.n1][c.n0]            # 8-bit
split = lo + (((hi - lo) * p) >> 8)        # 32-bit unsigned arithmetic
if split <= code:  bit = 1; lo = split
else:              bit = 0; hi = split
c.n[bit] += 2                              # stored as 8 bits
if hi - lo < 0x100:                        # single renormalisation step
    code = ((code & 0xFFFF) << 8) | next_byte()
    lo   = (lo   & 0xFFFF) << 8
    hi   = (hi   & 0xFFFF) << 8
    if lo >= hi: hi = 0x1000000
return bit
```
`PROB[t][k] = floor((256*k + floor(t/2)) / t) mod 256` for `1 <= t <= 127`, `1 <= k <= 127`
(the decoder never reads other entries: `1 <= n0 < n0+n1 <= 127`).

Note the coder has no carry propagation; `hi` is clamped to 0x1000000 instead. An encoder
must mirror exactly this interval arithmetic (§11.2).

### 3.3 Context sets
Per plane (contexts are reset to (1,1) at the start of every plane record):

* `SIG[s][j]`, s = 0..15, j = 0..3 — "coefficient is nonzero" contexts.
* `MAG[s][j]`, s = 0..15, j = 0..3 — "magnitude continues" contexts.
* `SGN[i]`, i = 0..35 — sign contexts.
* `BLK[i]`, i = 0..7 — "2x2 block has a nonzero coefficient" contexts.
* `EXB` — one context for the binary mantissa bits of escape coding.

The context *set* index `s` is `orient + 4*pz + 8*sm`, where `orient` is the band
orientation (§4), `pz` is 1 when the parent coefficient is zero (block mode only, §5.2;
always 0 in raster mode) and `sm` is 1 when `-3 <= L + U <= 3` (signed sum of the left and
upper neighbour values, see §5).

Helper definitions for a neighbour value `v` (a signed 16-bit coefficient):
* `a(v) = |v| & 0xFF` (absolute value truncated to 8 bits — a value of magnitude 256 behaves
  like 0 here; reproduce this).
* `nz(v) = 1 if a(v) != 0 else 0`
* `cls(v) = 0 if v == 0, 1 if v < 0, 2 if v > 0` (uses the real value, not `a(v)`)

### 3.4 Record length
The plane record is `6 + 3 + R` bytes where `R` is the number of `next_byte()` calls the
decoder made while decoding the plane. The next plane record starts immediately after.

## 4. Coefficient plane layout

A plane of `PW x PH` samples is held as a `PW x PH` array of signed 16-bit coefficients in
the usual Mallat (dyadic, in-place) layout.

Number of decomposition levels:
```
L = 0; w = PW; h = PH
while L < 4 and w even and h even: L += 1; w /= 2; h /= 2
```
(640x480 luma: L = 4, coarsest 40x30; 320x240 chroma: L = 4, coarsest 20x15.)

Bands are decoded in this order, for `k = 0 .. L-1` (coarsest first), with
`bw = PW >> (L-k)`, `bh = PH >> (L-k)`:

| when      | band origin (x, y) | size     | orient | coding |
|-----------|--------------------|----------|--------|--------|
| k == 0    | (0, 0)             | bw x bh  | 0 (low-low)          | raster (§5.1) |
| every k   | (bw, 0)            | bw x bh  | 2 (right: horiz. high)| raster if k==0 else block (§5.2) |
| every k   | (0, bh)            | bw x bh  | 3 (bottom: vert. high)| idem |
| every k   | (bw, bh)           | bw x bh  | 1 (diagonal)          | idem |

For a band at level k >= 1 with origin (x0, y0), its parent band is the band of the same
orientation at level k-1, origin (x0/2, y0/2); the parent of coefficient (x, y) of the band
(band-relative) is parent-band coefficient (x/2, y/2).

If L == 0 (a plane dimension is odd) nothing is decoded at all and the coefficient array
is used as it is in memory; such sizes cannot occur with valid formats.

## 5. Coefficient decoding

`ZERO_ROW` is a row of zeros used as the "row above" for the first row of every band.

### 5.1 Raster mode (all bands of level 0)

```
up_row = ZERO_ROW
for y in 0..bh-1:
    left = 0
    for x in 0..bw-1:
        U = up_row[x]; Lv = left
        s = orient + 8*(abs(Lv + U) <= 3)
        v = decode_value(s, Lv, U, orient, first_ctx = SIG[s][nz(Lv) + 2*nz(U)])
        band[y][x] = v; left = v
    up_row = band[y]
```

`decode_value` (normal magnitude coding, header mode bits 5..7 == 0):
```
if decode(first_ctx) == 0: return 0
n = 0
repeat:
    n += 1
    j = (n < a(Lv)) + 2*(n < a(U))
until decode(MAG[s][j]) == 0
neg = decode(SGN[9*orient + 3*cls(Lv) + cls(U)])
return -n if neg else n          # stored as 16-bit
```

### 5.3 Escape magnitude coding (raster mode only, header mode bits 5..7 != 0)
Replaces the unary magnitude of §5.1 (significance and sign are unchanged):
```
if decode(first_ctx) == 0: return 0
t = 2
loop:
    j = (t <= a(Lv)) + 2*(t <= a(U))
    if decode(MAG[s][j]) == 1: break
    t *= 2
n = t/2 ; t = t/4
while t != 0:
    if decode(EXB): n += t
    t /= 2
neg = decode(SGN[...]) ; return ±n
```
(i.e. an Elias-gamma code whose zero-run bits use the MAG contexts.) Block-mode bands
(§5.2) always use unary magnitudes, even when the escape flag is set.

### 5.2 Block mode (bands of level k >= 1)

The band is processed in 2x2 blocks, block rows top to bottom, blocks left to right.
`flag[]` is a byte array of `bw/2 + 2` entries, zeroed at the start of each band;
`flag[j+1]` holds the "block j has a nonzero coefficient" flag of the most recently decoded
block in column j (so before block row r is processed it holds row r-1's flags).

```
up_row = ZERO_ROW
for by in 0 .. bh/2-1:                     # band rows 2by and 2by+1
    top = band[2by]; bot = band[2by+1]
    left_top = 0; left_bot = 0
    for j in 0 .. bw/2-1:                  # columns 2j, 2j+1
        P  = parent_band[by][j]
        pz = (P == 0)
        if pz:
            nzb = decode(BLK[flag[j] + 2*flag[j+1] + 4*flag[j+2]])
            flag[j+1] = nzb
            if nzb == 0:
                top[2j] = top[2j+1] = bot[2j] = bot[2j+1] = 0
                left_top = left_bot = 0
                continue
        s0 = orient + 4*pz                 # plus 8*sm per coefficient
        A = coef(s0, Lv=left_top, U=up_row[2j])            -> top[2j]
        B = coef(s0, Lv=A,        U=up_row[2j+1])          -> top[2j+1]
        C = coef(s0, Lv=left_bot, U=A)                     -> bot[2j]
        D = coef_last(s0, Lv=C,   U=B, forced = pz and A==B==C==0) -> bot[2j+1]
        flag[j+1] = (A|B|C|D) != 0
        left_top = B; left_bot = D
    up_row = bot
```
`coef(s0, Lv, U)` is `decode_value` of §5.1 with `s = s0 + 8*(abs(Lv+U) <= 3)`,
`first_ctx = SIG[s][nz(Lv)+2*nz(U)]` and sign context `SGN[9*orient + 3*cls(Lv) + cls(U)]`
(the sign context does not depend on `pz`).

`coef_last` is the same, except when `forced` is true: the significance bit is not coded
(the value is known to be nonzero) and the magnitude loop starts directly:
```
n = 1
while decode(MAG[s][(n < a(Lv)) + 2*(n < a(U))]) == 1: n += 1
```
followed by the sign as usual.

Band dimensions at levels >= 1 are always even.

## 6. Dequantisation

### 6.1 Step size
`sh = 0` if filter == 0x1A, else `sh = 2`.
```
f = q (as float)
if   f < 1:     g = 5000 / 1
elif f < 50:    g = 5000 / f
elif f <= 100:  g = (100 - f) * 2
else:           g = 0
step = trunc( (g * F01 + 2.0) * QSCALE[qtype] * 2^sh + 0.5 )      # double precision
```
`F01` is the single-precision constant 0.1 (= 0.100000001490116119384765625).
`QSCALE = [1.0, sqrt2f, 1.0, 1.0]` where `sqrt2f` is the single-precision value
1.41421353816986083984375 (0x3FB504F3). Arithmetic is done in double precision on the
x87 with that order of operations: `((g*F01) + 2.0) * QSCALE` then `* 2^sh` then `+ 0.5`.
Steps for every q are listed in Appendix A.

### 6.2 Dequantiser types (applied to every coefficient of the plane, LL included)
All results are truncated to 16 bits.
* qtype 0 ("uniform"): `v == 0 -> 0`, else `(v - (v < 0)) * step + (step >> 1)`
* qtype 1 ("third"), qtype 2 ("smooth"): `v * step`
* qtype 3 ("shift"): `v << b` where `b` = number of significant bits of `step`
  (`b = 1` for step 0 or 1, `b = 2` for 2..3, `b = 3` for 4..7, ...).

## 7. Inverse wavelet transform

All 1-D filters operate in place on a line `x[0..n-1]` (a row, or a column with stride)
whose first half `x[0..n/2-1]` is the low-pass and second half the high-pass part, and
produce interleaved samples. Intermediate arithmetic is 32-bit signed with arithmetic
right shifts; results are stored as 16 bits (truncation).

### 7.1 Filter 0x1A ("2/6") — 2-D procedure
For `lvl = L-1 down to 0`: `w = PW >> lvl`, `h = PH >> lvl`.
1. Each row `y < h`: with `m = w/2`, `A[i] = x[i]`, `B[i] = x[m+i]` (i < m), extended by
   `A[-1] = A[1]`, `A[m] = A[m-1]`:
   ```
   d = ((A[i-1] - A[i+1] + 4) >> 3) + B[i]
   x[2i] = A[i] + d ;  x[2i+1] = A[i] - d
   ```
2. Each column `x < w`: same with `m = h/2`, but
   ```
   x[2i] = (A[i] + d + 1) >> 1 ;  x[2i+1] = (A[i] - d + 1) >> 1
   ```
(rows first, then columns; no band scaling.)

Edge quirk: when `m == 1` the vendor code sets `A[-1]` from a not-yet-written scratch slot
(stale stack data) before `A[1] = A[0]`; see §7.7.

### 7.2 Filters 0x61/0x62/0x63/0x35/0x36 — 2-D procedure
Each filter has two scale factors `SL`, `SH` (out of 1024):

| id   | name (ours)      | SL   | SH   |
|------|------------------|------|------|
| 0x61 | 9/7 lifting      | 775  | 1353 |
| 0x62 | 9/7 integer      | 1024 | 1024 |
| 0x63 | same inverse as 0x62 (encoder-side SSE variant) | 1024 | 1024 |
| 0x35 | 5/3 lifting      | 512  | 2048 |
| 0x36 | 5/3 integer var. | 2048 | 512  |

For `lvl = L-1 down to 0`: `w = PW >> lvl`, `h = PH >> lvl`:
1. if `SL != 1024`: every coefficient of the top-left `w/2 x h/2` quadrant
   `v = (v*SL + 512) >> 10`
2. if `SH != 1024`: every coefficient of the bottom-right `w/2 x h/2` quadrant
   `v = (v*SH + 512) >> 10`
3. inverse 1-D filter on every column `x < w` (length h)
4. inverse 1-D filter on every row `y < h` (length w)

### 7.3 1-D inverse 0x62/0x63 (9/7 integer)
`m = n/2`, `A[i] = x[i]`, `B[i] = x[m+i]`; extension (assignments in this order):
`A[-1]=A[1]; A[m]=A[m-1]; A[-2]=A[2]; A[m+1]=A[m-2]; B[-1]=B[0]; B[m]=B[m-2]; B[-2]=B[1];
B[m+1]=B[m-3]`. For i in 0..m-1:
```
x[2i]   = (16*A[i] - 5*(A[i-1] + A[i+1] - 17*A[i])
                   - 3*(B[i+1] + B[i-2] - 16*(B[i] + B[i-1])) + 64) >> 7
S       = 12*(A[i] + A[i+1]) + 3*B[i-1] - 24*B[i] + 3*B[i+1] - B[i-2] + 2*B[i] - B[i+2]
x[2i+1] = (-13*(A[i] + A[i+1]) + 2*(5*S - 8*(A[i-1] + A[i+2])) + 128) >> 8
```
The extension assignments are executed in that order on one scratch buffer, so with small
`m` later ones read earlier ones (m = 2 is fully defined that way). With `m == 1`, `A[1]`
and `A[2]` are read before being written: see §7.7.

### 7.4 1-D inverse 0x61 (9/7 lifting, 16-bit)
Work array `s[2i] = x[i]`, `s[2i+1] = x[m+i]` (16-bit values, sums in 32 bits):
```
s[0] -= (113*s[1]) >> 7
for k = 2,4,..,n-2:  s[k] -= (113*(s[k-1] + s[k+1])) >> 8
for k = 1,3,..,n-3:  s[k] -= (113*(s[k-1] + s[k+1])) >> 7
s[n-1] -= (113*s[n-2]) >> 6
s[0] += (27*s[1]) >> 8
for k = 2,4,..,n-2:  s[k] += (27*(s[k-1] + s[k+1])) >> 9
for k = 1,3,..,n-3:  s[k] += (203*(s[k-1] + s[k+1])) >> 7
s[n-1] += (203*s[n-2]) >> 6
x[k] = s[k]
```
Within one step the updated positions only read positions of the other parity, so every
step can be computed in parallel; every store truncates to 16 bits.

### 7.5 1-D inverse 0x35 (5/3 lifting, 16-bit)
```
s as in 7.4
for k = 2,4,..,n-2:  s[k] -= (s[k-1] + s[k+1]) >> 2      # s[0] is not updated
for k = 1,3,..,n-3:  s[k] += (s[k-1] + s[k+1]) >> 1
s[n-1] += s[n-2]
```

### 7.6 1-D inverse 0x36 (5/3 integer variant)
`A`, `B` as in 7.3, extension `A[-1]=A[1]; A[m]=A[m-1]; B[-1]=B[0]; B[m]=B[m-2]`:
```
x[2i]   = (A[i] + B[i] + B[i-1]) >> 1
x[2i+1] = ((A[i] + A[i+1] + B[i-1] + B[i+1] - 2*B[i]) >> 2) - B[i]
```

### 7.7 Planes with a one-sample coarsest band
Filters 0x1A and 0x62/0x63 on a line of length 2 (`m == 1`) read extension values the driver
has not yet written in that call; they hold whatever earlier lines, planes or frames left in
its working memory. This happens for planes whose side equals `2^L` (coarsest band size 1),
e.g. 16x16 pictures, chroma of 32-pixel-wide pictures, or any picture 16 pixels high. Whenever
every plane's coarsest band is at least two samples in both directions the output is fully
defined by the stream. This decoder uses `A[-1] = A[0]` there (and the in-order extension of
§7.3 otherwise); the encoder never writes such sizes.

## 8. Sample reconstruction
For every plane sample: `p = (c + (dc << sh) + ((1 << sh) >> 1)) >> sh`, clamped to
0..255 (`sh` from §6.1, `dc` from the header). Values of `(c + ...) >> sh` outside
-512..511 read outside the vendor clamp table (undefined; never happens for sane streams).

## 9. Alternative plane coder (mode byte == 0x12) — NOT SPECIFIED
If the first header byte is exactly 0x12, the plane is decoded by a separate, older
coder; `quant`, `filter`, `qtype` and `dc` header fields are read but the wavelet path of
§5–§8 is skipped. What is known from the binary (structure only, not verified):
* Its own adaptive binary range decoder with the same interval arithmetic as §3.1 but
  different models: counter pairs whose increment is 2 or 4 depending on how skewed they
  are, halving when the total would exceed 255, and a 256x256 probability table
  `P[t][k] = (256k + t/2) / t`.
* A few Elias-gamma style header numbers (number of levels, a shift, a signed offset),
  a step derived from `100*q` through a curve similar to §6.1, then significance-map
  decoding of 32-bit coefficients with 8x8 block flags, followed by a separate
  (floating-point) inverse transform; output samples are the 32-bit values clamped to
  0..255 (no `dc`/`sh` step).
The vendor encoder never produces this mode (its option parser can set the low five
bits of the mode byte only from a "-v" option that the driver never passes), and neither
sample uses it.

## 10. Colour conversion (decoder output, BGR24)
The decoder output is a bottom-up DIB: output row `i` (first row in the buffer is i = 0)
is built from luma row `H-1-i` and chroma row `(H-1-i) >> 1`; pixel `x` uses chroma
sample `x >> 1`. For each pixel (integer arithmetic, `>>` arithmetic shift):
```
y  = (((max(Y - 16, 0)) << 3) * 9576) >> 16
cb = (U - 128) << 3 ;  cr = (V - 128) << 3
R  = clamp8(y + ((cr * 13123) >> 16))
G  = clamp8(y + (((cb * -3218) >> 16) + ((cr * -6686) >> 16)))
B  = clamp8(y + ((cb * 16591) >> 16))
```
written as bytes B, G, R. (This is the MMX path the driver selects on every CPU with MMX.)
Other output formats the driver offers (16/32-bit RGB, I420/IYUV, YV12, YUY2/YUYV/V422,
YVYU, UYVY) are not specified here.

## 11. Encoder

### 11.1 Vendor encoder (static analysis only)
The vendor encoder refuses to start on or after 2003-05-20 (a date check in its compress-begin
handler), so it cannot be run today and none of its output was used here. From its option
handling: quality comes from an 80-byte driver state (20 int32: Speed, ScalingType, RateControl,
Bitrate, frame rate, QuantizationLevel 0..31, ...), not from ICCOMPRESS.dwQuality. Speed (2..5)
selects luma/chroma filter and dequantiser: 2 → 0x62/0 both; 3 → 0x62/0, 0x36/1; 4 → 0x36/1 both;
5 → 0x1A/1 both. Without rate control `quality = 10000 - QuantizationLevel*10000/31`, luma
`q = quality/100`, chroma `q = quality/125` (`/100` at Speed 5). It writes mode 0x13 only.

### 11.2 Range encoder

The encoder keeps the same `hi`, `lo` (start `hi = 0x1000000`, `lo = 0`) and the same
context counters, and applies exactly the decoder's update for every bit `b`:
```
(halve counters as in 3.2)
split = lo + (((hi - lo) * PROB[n0+n1][n0]) >> 8)
if b: lo = split  else: hi = split
c.n[b] += 2
if hi - lo < 0x100:
    emit_byte((lo >> 16) & 0xFF)
    lo = (lo & 0xFFFF) << 8
    hi = (hi & 0xFFFF) << 8
    if lo >= hi: hi = 0x1000000
```
The three `rc_init` bytes are the first three bytes produced, i.e. the stream is
`emitted bytes` followed by a 3-byte flush of `v = hi - 1` (big-endian, 24 bits). As the
decoder only ever compares `code` with values in `[lo, hi)` taken modulo 2^24 in the same
way, any `code` in `[lo, hi)` decodes identically; emitting `lo`'s top byte keeps it there
without carries, and the flush value `hi - 1` lies in the final interval. The decoder
reads one byte per renormalisation, the same count as the encoder emits, so the record
holds `3 + R` range-coder bytes with R = number of emitted bytes (3.4).

### 11.3 This implementation's encoder
Every picture is converted to BT.601 limited-range 4:2:0 and each plane written with filter
0x1A, dequantiser 1 and `q = 100` (step 3), header mode 0x33 (escape magnitudes on level 0).
The plane mean goes into the `dc` field; the analysis is the floating-point inverse of §7.1
per level from the finest (columns as sum and difference, rows as mean and half difference, the
high band minus `(A[i-1] - A[i+1]) / 8`), quantised by rounding to the nearest multiple of the step.


## Appendix A. Step sizes (§6.1)
Columns: filter 0x1A (sh=0) with qtype 0/2/3 and qtype 1; other filters (sh=2) with
qtype 0/2/3 and qtype 1. q > 100 behaves like q = 100+.

| q | sh0 qt!=1 | sh0 qt1 | sh2 qt!=1 | sh2 qt1 |
|---|---|---|---|---|
| 0 | 502 | 710 | 2008 | 2840 |
| 1 | 502 | 710 | 2008 | 2840 |
| 2 | 252 | 356 | 1008 | 1426 |
| 3 | 169 | 239 | 675 | 954 |
| 4 | 127 | 180 | 508 | 718 |
| 5 | 102 | 144 | 408 | 577 |
| 6 | 85 | 121 | 341 | 483 |
| 7 | 73 | 104 | 294 | 415 |
| 8 | 65 | 91 | 258 | 365 |
| 9 | 58 | 81 | 230 | 326 |
| 10 | 52 | 74 | 208 | 294 |
| 11 | 47 | 67 | 190 | 268 |
| 12 | 44 | 62 | 175 | 247 |
| 13 | 40 | 57 | 162 | 229 |
| 14 | 38 | 53 | 151 | 213 |
| 15 | 35 | 50 | 141 | 200 |
| 16 | 33 | 47 | 133 | 188 |
| 17 | 31 | 44 | 126 | 178 |
| 18 | 30 | 42 | 119 | 168 |
| 19 | 28 | 40 | 113 | 160 |
| 20 | 27 | 38 | 108 | 153 |
| 21 | 26 | 37 | 103 | 146 |
| 22 | 25 | 35 | 99 | 140 |
| 23 | 24 | 34 | 95 | 134 |
| 24 | 23 | 32 | 91 | 129 |
| 25 | 22 | 31 | 88 | 124 |
| 26 | 21 | 30 | 85 | 120 |
| 27 | 21 | 29 | 82 | 116 |
| 28 | 20 | 28 | 79 | 112 |
| 29 | 19 | 27 | 77 | 109 |
| 30 | 19 | 26 | 75 | 106 |
| 31 | 18 | 26 | 73 | 103 |
| 32 | 18 | 25 | 71 | 100 |
| 33 | 17 | 24 | 69 | 97 |
| 34 | 17 | 24 | 67 | 95 |
| 35 | 16 | 23 | 65 | 92 |
| 36 | 16 | 22 | 64 | 90 |
| 37 | 16 | 22 | 62 | 88 |
| 38 | 15 | 21 | 61 | 86 |
| 39 | 15 | 21 | 59 | 84 |
| 40 | 15 | 21 | 58 | 82 |
| 41 | 14 | 20 | 57 | 80 |
| 42 | 14 | 20 | 56 | 79 |
| 43 | 14 | 19 | 55 | 77 |
| 44 | 13 | 19 | 53 | 76 |
| 45 | 13 | 19 | 52 | 74 |
| 46 | 13 | 18 | 51 | 73 |
| 47 | 13 | 18 | 51 | 71 |
| 48 | 12 | 18 | 50 | 70 |
| 49 | 12 | 17 | 49 | 69 |
| 50 | 12 | 17 | 48 | 68 |
| 51 | 12 | 17 | 47 | 67 |
| 52 | 12 | 16 | 46 | 66 |
| 53 | 11 | 16 | 46 | 64 |
| 54 | 11 | 16 | 45 | 63 |
| 55 | 11 | 16 | 44 | 62 |
| 56 | 11 | 15 | 43 | 61 |
| 57 | 11 | 15 | 42 | 60 |
| 58 | 10 | 15 | 42 | 59 |
| 59 | 10 | 14 | 41 | 58 |
| 60 | 10 | 14 | 40 | 57 |
| 61 | 10 | 14 | 39 | 55 |
| 62 | 10 | 14 | 38 | 54 |
| 63 | 9 | 13 | 38 | 53 |
| 64 | 9 | 13 | 37 | 52 |
| 65 | 9 | 13 | 36 | 51 |
| 66 | 9 | 12 | 35 | 50 |
| 67 | 9 | 12 | 34 | 49 |
| 68 | 8 | 12 | 34 | 48 |
| 69 | 8 | 12 | 33 | 46 |
| 70 | 8 | 11 | 32 | 45 |
| 71 | 8 | 11 | 31 | 44 |
| 72 | 8 | 11 | 30 | 43 |
| 73 | 7 | 10 | 30 | 42 |
| 74 | 7 | 10 | 29 | 41 |
| 75 | 7 | 10 | 28 | 40 |
| 76 | 7 | 10 | 27 | 38 |
| 77 | 7 | 9 | 26 | 37 |
| 78 | 6 | 9 | 26 | 36 |
| 79 | 6 | 9 | 25 | 35 |
| 80 | 6 | 8 | 24 | 34 |
| 81 | 6 | 8 | 23 | 33 |
| 82 | 6 | 8 | 22 | 32 |
| 83 | 5 | 8 | 22 | 31 |
| 84 | 5 | 7 | 21 | 29 |
| 85 | 5 | 7 | 20 | 28 |
| 86 | 5 | 7 | 19 | 27 |
| 87 | 5 | 7 | 18 | 26 |
| 88 | 4 | 6 | 18 | 25 |
| 89 | 4 | 6 | 17 | 24 |
| 90 | 4 | 6 | 16 | 23 |
| 91 | 4 | 5 | 15 | 21 |
| 92 | 4 | 5 | 14 | 20 |
| 93 | 3 | 5 | 14 | 19 |
| 94 | 3 | 5 | 13 | 18 |
| 95 | 3 | 4 | 12 | 17 |
| 96 | 3 | 4 | 11 | 16 |
| 97 | 3 | 4 | 10 | 15 |
| 98 | 2 | 3 | 10 | 14 |
| 99 | 2 | 3 | 9 | 12 |
| 100 | 2 | 3 | 8 | 11 |
| 101 | 2 | 3 | 8 | 11 |
| 255 | 2 | 3 | 8 | 11 |

# VSS Codec Light (FourCC `VSSV`) — bitstream specification

The coding of the VSS Codec Light Video for Windows driver (`vsslight.dll`), as implemented by
`VssvVideoDecoder` and `VssvVideoEncoder`.

## Sources

Rung 2 of the repository's sourcing ladder: the only implementation is the proprietary vendor
driver, and no specification, paper or third-party write-up of the format exists. This document was
written from static analysis of the driver's decoder and from black-box runs of the driver under
Wine through a Video for Windows host (`ICCompress` / `ICDecompress`, 24-bit RGB). The code here
was written from this document alone; names and structure are ours. Constants and tables (scans,
model initialisations, magnitude classes, dequantiser shifts and scales, transform, filter and
colour coefficients) are copied exactly from the driver.

Status markers: **[verified]** = bit-exact against the vendor driver; **[assumed]** = read from the
driver's code but not exercised by any available stream; **[unsupported]** = recognised and refused.

## Verification

* Both public sample films (`strv4-vss-150.avi`, `strv4-vss-300.avi`, 320x240, 1499 pictures each,
  wavelet intra frames and 16x16 / 8x8 predicted frames): every picture identical to the driver's
  BGR24 output (`VssvRealSampleOracleTests`, explicit, digests of the driver output).
* Streams written by the driver's own encoder (64x48, 320x240, 120 real pictures over four sequences,
  quantisers 15 to 18): identical.
* Streams written by `VssvVideoEncoder` (quantisers 0, 8, 16, 31; 16x16 to 320x240; 60 pictures
  crossing a sequence boundary; all eight intra modes, intra and skipped macroblocks in predicted
  frames) decoded by the driver: identical. Two of them are committed as digests
  (`VssvVideoCodecTests.SyntheticStreamDecodesLikeTheVendorDriver`).

## Refused by name

B frames (frame type 2), skip frames (type 3), predicted frames with more or fewer than one
reference, the alternative macroblock layer (`alt_layer`), the VLC macroblock layer (`vlc` flag or
section kind 3), reduced-resolution sequences (`scale` 1 and 2), stream versions above 19, wavelet
plane versions below 19, the wavelet filters `'a'` and `'c'`, skipped-macroblock kind 1 and
macroblock quantisers above 31.

## Not verified

The lifting 5/3 wavelet `'5'`, the wavelet quantiser kinds smooth, shift and adaptive (the films
use `'b'` with uniform steps for luma and `'6'` with "third" steps for chroma), the Exp-Golomb
coefficient code, partition modes 1, 2 and 4 to 6, the doubled deblocking strength and `simple`
sequences occur in no available stream; they follow the driver's code as read. Pictures whose
sides are not multiples of 16 are decoded as a crop of the padded coded picture, but the driver
itself refuses to open them, so that crop is checked against nothing. Wavelet planes with a side of
32 or less (chroma 16 or less) make the driver read uninitialised memory at the borders; its output
for them is not deterministic and is not reproduced.

## 1. Container

### 1.1 Format block (AVI `strf`)
A 40-byte BITMAPINFOHEADER (biCompression `VSSV`, biBitCount 24, biSizeImage = padded W×H×3)
followed by 4 extra bytes (zero in every observed stream). The decoder takes nothing from it that
is not repeated in the sequence header.

### 1.2 Packets
A packet (one AVI chunk) is a list of chunks, each starting with the three bytes `STC` and a type byte:

| type | content |
|---|---|
| 1 | sequence header: `u8 len`, then `len` bytes of bit-packed fields (1.3) |
| 2 | frame: `u8 len`, `len` bytes of bit-packed frame header (1.4), then sections (1.5) up to the next `STC` |
| 3 | end of packet marker (no payload) |

All bit fields are read MSB first. A key packet is `STC1 … STC2 … STC3`; other packets are
`STC2 … STC3`. Encoders observed: a sequence header precedes every intra frame and the frame
number restarts at 0 after it (vendor GOP 30; sample files GOP 50).

### 1.3 Sequence header
In order (bits): `version 8` (19 in all streams; decoder rejects values above its own), `width 12`,
`height 12`, `scale 3`, `simple 1`; if `simple = 0`: `a 8`, `b 8`, `c 4`, `d 4`, else `e 1`; then
`g 4`, `h 4`, `pad 5`, `q 8`, `f320 1`, `f322 1`, `dct_intra 1`, `dbl_strength 1`, `vlc 1`,
`timing 1`, `pad 4`, `pad 8`, and if `timing`: `t1 32`, `t2 32` (time base, e.g. 150000 / 150).

* Coded (padded) size: width and height rounded up to multiples of 16. Output is the top-left
  `width × height` crop.
* `scale`: 0 normal; 1 = 3/4 and 2 = 1/2 reduced-resolution coding **[unsupported]**; other values
  behave as 0.
* `dct_intra = 0`: intra frames are wavelet-coded (2). `dct_intra = 1`: intra frames are
  macroblock-coded (3) — this is what the vendor encoder produces.
* `vlc = 1`: macroblock data in a bit-oriented VLC layer **[unsupported]**.
* `dbl_strength = 1`: deblocking strength doubled **[assumed]**.
* Every sequence header resets all adaptive models of section 3.2.

Values seen: sample films `simple 0, a b c d = 1 1 1 1, g 2, dct_intra 0, timing 1`; vendor encoder
identical except `pad5 = 1`, `dct_intra 1`.

### 1.4 Frame header
`num 8`, `type 2` (0 intra, 1 P, 2 B **[unsupported]**, 3 skip **[unsupported]**),
`q` = 7 bits for intra, 5 bits otherwise, `f10 1` (always 1 seen).
Intra frames: one further bit (1 in vendor output, ignored), zero padding to the header length (5 bytes).
Non-intra frames: `nref 2`, per reference `sign 1, mag 3` (reference number = `num − mag` if
sign 0 else `num + mag`), seven `partition-enable` bits for the partitions of 3.4 in the order
16×16, 16×8, 8×16, 8×8, 8×4, 4×8, 4×4, `alt_layer 1` (must be 0; 1 selects a different macroblock
layer **[unsupported]**), `coded 1` (0 = repeat the reference unchanged), then 16 bits ignored.
Observed P headers: one reference `num−1`; samples enable {16×16, 8×8}, vendor encoder {16×16}.

### 1.5 Sections
Each section: `u8 kind`, `u32le length`, `length` bytes. Kind 1 = wavelet buffer (Y, U, V planes
back to back), kind 0 = range-coded macroblock data, kind 3 = VLC data **[unsupported]**.
Wavelet intra frames carry (1, data), (0, empty); P and DCT-intra frames carry (1, empty), (0, data).

## 2. Wavelet intra frames [verified]

Each plane (Y at padded size, then U and V at half size) is coded independently.

### 2.1 Plane header (6 bytes)
`b0` (low 5 bits = plane version, must be > 18; high 3 bits non-zero = level-0 bands use the
Exp-Golomb magnitude code), `q` (1..100), `wavelet id` (ASCII), `quantiser kind`
(0 uniform, 1 "third", 2 smooth, 3 shift, 4 adaptive), `s16le offset`. Samples: luma
`13 21 62 00 63 00`, chroma `13 19 36 01 ..`.

### 2.2 Binary range decoder (24 bit)
State `high = 0x1000000`, `low = 0`, `code` = next 3 bytes big endian. A probability model is a
pair of counts (c0, c1), both starting at 1. Decoding one bit with model (c0, c1):
1. if `(c0+c1)·128 + c0 > 0x3fff`: `c0 −= c0>>1; c1 −= c1>>1`.
2. `d = c0+c1`, `p = (((d>>1) + c0·256) / d) & 0xff` (integer division).
3. `split = low + ((p·(high−low)) >> 8)`; if `split ≤ code`: bit 1, `low = split`, `c1 += 2`;
   else bit 0, `high = split`, `c0 += 2`.
4. if `high − low < 0x100`: `code = ((code & 0xffff)<<8) | next byte`, `low = (low & 0xffff)<<8`,
   `h' = (high & 0xffff)<<8`, `high = h'` if `low < h'` else `0x1000000`.
Bytes past the end read as 0. Models: 256 magnitude counts (16 groups × 8 models), 72 sign counts
(4 classes × 9), 8 block-significance models, 1 mantissa model; reset per plane.

### 2.3 Band layout
`levels` = number of times both dimensions can be halved while even, at most 4. Bands in Mallat
layout; let `bw = w>>(levels−i)`, `bh = h>>(levels−i)` for i = 0..levels−1.
For i = 0: four bands coded "root style": LL at (0,0) class 0, (bw,0) class 2, (0,bh) class 3,
(bw,bh) class 1. For i > 0: three bands coded "child style": (bw,0) class 2, (0,bh) class 3,
(bw,bh) class 1. Coefficients are stored as signed 16-bit.

### 2.4 Coefficient magnitude/sign
Contexts: `a` = left neighbour value, `b` = above neighbour value (0 outside the band).
Group base `g = (grp + (|a+b| < 4 ? 8 : 0)) · 8` models (grp given per band).
*Unary code*: `n = n0`; repeat: model index `(n < |a|&255) + 2·(n < |b|&255) + (n == 0 ? 4 : 0)`
in group g; bit 1 → n++, bit 0 → stop. If n ≠ 0 a sign bit follows from sign model
`(cls&3)·9 + t(a)·3 + t(b)` with t(0)=0, t(>0)=2, t(<0)=1; sign 1 = negative.
*Exp-Golomb code* (root bands when the plane flag is set): first bit with model
`4 + (|a|≠0) + 2(|b|≠0)`; 0 → value 0. Else `k = 2`; while bit(model `(k ≤ |a|) + 2(k ≤ |b|)`) = 0:
`k ·= 2`. Value starts at `k/2`, then for `j = k/4, k/8, … , 1`: a bit from the mantissa model adds j.
Then the sign as above.

### 2.5 Root bands
Raster order, unary or Exp-Golomb code with grp = cls; `a` = previous value in the row (0 at row
start), `b` = value above in the same band (0 in the first row).

### 2.6 Child bands
Processed in 2×2 blocks, raster over blocks. Parent = coefficient at (x/2, y/2) relative to the
band's position in the next-coarser level. A per-block-column flag row (initially 0, with one 0
guard entry on each side) remembers whether the block above was non-zero.
If the parent is 0: read a block flag with model `f[j−1] + 2f[j] + 4f[j+1]` (j = block column);
0 → all four zero, flag j = 0, left contexts reset to 0, next block. Otherwise (parent non-zero, or
flag 1) decode with unary code, grp = cls + (parent zero ? 4 : 0):
`c00` (a = left of row 0, b = above c00), `c01` (a = c00, b = above c01), `c10` (a = left of row 1,
b = c00), `c11` (a = c10, b = c01; if parent zero and c00=c01=c10=0 the unary counter starts at 1,
i.e. c11 cannot be zero). Flag j = any of the four non-zero; left contexts become c01 / c11;
"above" for the next block row is the second row of this block row.

### 2.7 Dequantisation
`f = clamp(q, 1, 100)`; `t = (100−f)·2` if f ≥ 50 else `float32(5000/f)`;
`step = trunc((t/10 + 2) · factor · 4 + 0.5)` evaluated in double precision, with factor 1.0 for
all kinds except "third" = `float32(√2)`. Non-zero values: uniform `s16((v − (v<0)) · step + step/2)`
(step/2 integer), third and smooth `s16(v · step)`, shift `s16(v << (floor(log2 step) + 1))`,
adaptive unchanged **[assumed for kinds 2–4]**.

### 2.8 Inverse transform
For level l = levels−1 … 0 on the `wl × hl` top-left area: scale the top-left quadrant by `S_tl`
and the bottom-right quadrant by `S_br` (`v = s16((v·S + 0x200) >> 10)`, skipped when S = 0x400),
then apply the 1-D inverse to every column, then to every row. In the 1-D inverse the first half
of the vector is the low band L, the second the high band H (length hf = n/2):

* `'b'` (0x62, S_tl = S_br = 0x400), mirrored extension `L[−1]=L[1], L[−2]=L[2], L[hf]=L[hf−1],
  L[hf+1]=L[hf−2], H[−1]=H[0], H[−2]=H[1], H[hf]=H[hf−2], H[hf+1]=H[hf−3]`:
  `x[2k] = (101L[k] − 5(L[k−1]+L[k+1]) + 48(H[k−1]+H[k]) − 3(H[k−2]+H[k+1]) + 64) >> 7`,
  `x[2k+1] = (107(L[k]+L[k+1]) − 16(L[k−1]+L[k+2]) − 220H[k] + 30(H[k−1]+H[k+1]) − 10(H[k−2]+H[k+2]) + 128) >> 8`.
* `'6'` (0x36, S_tl = 0x800, S_br = 0x200), `L[hf]=L[hf−1], H[−1]=H[0], H[hf]=H[hf−2]`:
  `x[2k] = (L[k] + H[k−1] + H[k]) >> 1`, `x[2k+1] = ((L[k]+L[k+1]+H[k−1]+H[k+1]−2H[k]) >> 2) − H[k]`.
* `'5'` (0x35, S_tl = 0x200, S_br = 0x800): interleave (even = L, odd = H); for even i = 2..n−2:
  `x[i] −= (x[i−1]+x[i+1]) >> 2`; for odd i = 1..n−3: `x[i] += (x[i−1]+x[i+1]) >> 1`;
  `x[n−1] += x[n−2]`. **[assumed: not in the samples]**
* `'a'` (0x61) and `'c'` (0x63, an alternative of 'b' used only on CPUs with SSE but no SSE2):
  **[unsupported]**.
All results stored as s16. Output sample = `clamp((v + 4·offset + 2) >> 2, 0, 255)`.
Limitation: for planes with a dimension ≤ 32 (chroma ≤ 16) the vendor implementation reads
uninitialised memory at the borders; such output is not deterministic and not specified.

## 3. Macroblock frames (P frames, and intra frames when dct_intra = 1)

### 3.1 Range decoder (32 bit) [verified]
State: `code` = first 4 bytes big endian, `low = 0`, `range = 0xffffffff`; all arithmetic mod 2^32;
bytes past the end read as 0.
*Normalise*: loop: if `(low XOR (low+range)) < 2^24`: shift; else if `range > 0xffff`: stop;
else `range = (−low) & 0xffffff` and shift. Shift: `code = (code<<8)|next byte`,
`range <<= 8`, `low <<= 8`.
*Symbol* with model (ordered list of (symbol, freq), total T): `r = range / T`,
`t = (code − low) / r`; walk the list accumulating frequencies until `cum + f > t`; that entry is
decoded; `low += cum·r`, `range = f·r`, normalise, update the model.
*Raw n bits*: `range >>= n`, `v = (code − low) / range`, `low += v·range`, normalise.
*Model update* (increment `inc`, limit `lim`): `T' = T + inc`; if `T' > lim`: every frequency
`f −= f>>1` and `T' = inc + Σf`. Then the decoded entry's frequency += inc; if it is not the first
entry and its new frequency exceeds the previous entry's frequency, the two entries swap places.
Initial list: symbols 0..n−1 in order, frequency 1 unless stated.

### 3.2 Models (reset by every sequence header) [verified unless noted]

| name | symbols | inc | limit |
|---|---|---|---|
| skip flag | 2 | 2 | 0x40 |
| skip kind | 2 | 2 | 0x80 |
| intra flag | 2 | 2 | 0x20 |
| intra mode | 8 | 2 | 0x80 |
| partition | 7 | 8 | 0x200 |
| reference select | 4 | 2 | 0x40 [assumed] |
| MVD magnitude class, per component x/y | 17 | 0x40 | 0x2000 |
| MVD sign, per component | 2 | 2 | 0x80 |
| CBP, per set s, 21 models | 2 | 8 | 0x100 |
| 8×8 level class [set][ctx 0..15][position 0..63] | 4 | 2 | 0x400 |
| 8×8 magnitude [set][22 classes] | 19 | 8 | 0x800 |
| 4×4 level class [set][ctx][position 0..15] | 4 | 2 | 0x800 |
| 4×4 magnitude [set][position] | 19 | 8 | 0x1000 |

Level-class models start with symbol-0 frequency `Z8[pos]` / `Z4[pos]` (pos = raster position):
`Z8 = 1,2,2,4,4,4,4,4, 2,2,4,4,4,4,4,4, 2, then 4 ×47`;
`Z4 = 1,2,2,4, 2,2,4,4, 2,4,4,4, 4,4,4,4`.
End-of-block suppression: for contexts `ctx < 8` or `ctx & 3 == 0`, walk the zig-zag scan from its
third entry, with `prev` = previous scan position and `cur` = current one: if
`prev = cur ± (N−1)` (diagonal step) and `ctx < 8`, or else if `prev ∈ {cur−1, cur−N}` and
`ctx & 3 == 0`, set the frequency of symbol 3 in model [ctx][cur] to 0 (and reduce T).
(N = 8 or 4.) A zero-frequency symbol can never be decoded (encoders must emit 0s instead).

Zig-zag scans (raster positions):
`ZZ8 = 0 1 8 16 9 2 3 10 17 24 32 25 18 11 4 5 12 19 26 33 40 48 41 34 27 20 13 6 7 14 21 28 35 42
49 56 57 50 43 36 29 22 15 23 30 37 44 51 58 59 52 45 38 31 39 46 53 60 61 54 47 55 62 63`,
`ZZ4 = 0 1 4 8 5 2 3 6 9 12 13 10 7 11 14 15`.
8×8 magnitude class by raster position:
`0 1 3 6 13 13 15 15 2 4 7 10 13 13 15 15 5 8 11 11 16 16 19 19 9 12 11 11 16 16 21 21
14 14 17 17 21 21 21 21 14 14 17 17 21 21 21 21 18 18 20 21 21 21 21 21 18 18 20 21 21 21 21 21`.

### 3.3 Frame layout
Macroblocks of 16×16 in raster order. A frame has one MV field per reference with one (x, y)
entry per 4×4 luma block, cleared to (0,0) at frame start; intra and skipped macroblocks leave
(0,0). Width of the field `FW = padded width / 4`.

### 3.4 Macroblock syntax
```
if P frame:
    skip = sym(skip flag)
    if skip: kind = sym(skip kind); [nref ≥ 2: further reference symbols, unsupported]; done
    intra = sym(intra flag)
else intra = 1                                  (macroblock-coded intra frame)
if intra:
    mode = sym(intra mode); cbp = CBP(set 0)
else:
    part = (number of enabled partitions ≥ 2) ? sym(partition) : 0
    cbp = CBP(set 1)
    [nref ≥ 2: reference select, unsupported]
    for each partition block: mvd_x = MVD(0); mvd_y = MVD(1)     (all blocks first)
coefficients: luma 8×8 blocks k = 0..3 (raster) with cbp bit k, set 1;
              then if cbp bit 4: four U 4×4 blocks (raster), set 0;
              then if cbp bit 5: four V 4×4 blocks, set 0.
```
*Skip kind 0*: copy the co-located 16×16 / 8×8 area of the reference. Kind 1 never occurred and
its reconstruction is undefined in the decoder (it leaves the macroblock buffer untouched)
**[unsupported]**.

*CBP(s)*: models m[0..20] of set s: `b0 = sym(m0)`, `b1 = sym(m[1+b0])`, n = b0+b1,
`b2 = sym(m[3+n])`, n += b2, `b3 = sym(m[6+n])`, n += b3, `bu = sym(m[10+n])`, n += bu,
`bv = sym(m[15+n])`; cbp = b0 | b1<<1 | b2<<2 | b3<<3 | bu<<4 | bv<<5.

*MVD(c)*: `s = sym(class c)`; s = 0 → 0. Else `pos = sym(sign c)`, `n = s−1`,
magnitude = 1 if n = 0 else `2^n + raw(n)`; value = pos ? +mag : −mag. The decoded value is in
half-pel units; it is doubled (quarter-pel storage) before prediction is added.

*Partitions* (mode: block size; blocks in raster order inside the MB): 0 16×16, 1 16×8, 2 8×16,
3 8×8, 4 8×4, 5 4×8, 6 4×4. Only 0 and 3 occur in available streams; the transform layout for
modes 4–6 is **[assumed]** to stay four 8×8 luma blocks.

### 3.5 Motion vector prediction [verified for modes 0 and 3]
For a block at 4×4-grid position (gx, gy) and width w (in 4-pel units), with field F:
* gx = 0 and gy = 0: A = B = C = D = (0,0).
* gx = 0, gy > 0: A = F[gy−1][w−1], B = F[gy−1][0], C = F[gy−1][1] if w = FW−1 else A, D = A.
* gy = 0, gx > 0: A = B = C = D = F[0][gx−1].
* otherwise: A = F[gy][gx−1] (left), B = F[gy−1][gx] (above),
  C = F[gy−1][gx+w] if gx+w < FW−1 else F[gy−1][gx+w−1], D = F[gy−1][gx−1].
Selector table `sel[block][mode]` (−1 = component-wise median of A, B, C; 0..3 = A, B, C, D):
block 0: −1,0,1,−1,−1,−1,−1; block 1: −1,2,0,−1,0,−1,−1; block 3: mode 4 → 0; block 4: mode 5 → 1;
block 5: mode 4 → 0, mode 5 → 1; block 6: mode 5 → 1; block 7: mode 4 → 0, mode 5 → 1;
all other entries −1. MV = predictor + 2·mvd (quarter-pel units, always even); the MV is written to
all field entries of the block before the next block is predicted.

### 3.6 Motion compensation [verified]
Luma: half-pel position `hx = (4·x + mvx) >> 1` (x = absolute block position), integer part
`hx >> 1`, fraction `hx & 1`; same vertically. Samples outside the plane are clamped to the edge
(each coordinate independently). Fractions: (0,0) copy; (1,0) `(a+b+1)>>1`; (0,1) `(a+c+1)>>1`;
(1,1) `(a+b+c+d+2)>>2`.
Chroma: block at (x/2, y/2) of size w/2 × h/2, quarter-pel position = the luma half-pel value;
integer `p>>2`, fraction `fx = p&3`, `fy`: copy when both are 0, else
`((4−fx)(4−fy)·a + fx(4−fy)·b + (4−fx)fy·c + fx·fy·d + 8) >> 4` with edge clamping.

### 3.7 Intra prediction [verified, all 8 modes]
Edges from the current frame before deblocking: T = row above (luma 16, chroma 8), L = column to
the left; 128 when the macroblock is in the first row / column. Luma n = 16 (h = 8), chroma n = 8
(h = 4), same mode for all three planes; `avg(p,q) = (p+q+1)>>1`.
0: P[y][x] = T[x]. 1: L[y]. 2: quadrants — top-left and bottom-right avg(L[y],T[x]),
top-right T[x], bottom-left L[y]. 3: avg(L[y],T[x]). 4: DC = (ΣT + ΣL + n) >> (luma 5, chroma 4).
5: rows < h: T[x], rows ≥ h: L[y]. 6: columns < h: L[y], columns ≥ h: T[y] (note: T indexed by
the row). 7: `den = 2n − x − y`, `P = (T[x]·(n−y) + L[y]·(n−x) + ((den+1)>>1)) / den`.

### 3.8 Coefficient blocks [verified]
Block of N×N (N = 8 luma, 4 chroma), set from 3.4. Flags per raster position, all 0 at start.
For each zig-zag position p: context = sum of the weights of flagged neighbours: left (p−1, if not
in column 0) weight 1; above (p−N) weight 2; above-left (p−N−1) weight 4; weight 8 for the
above-right (p−N+1) if p is not in the last column, not in the first row and that position comes
earlier in the scan, otherwise the below-left (p+N−1) if p is not in column 0, not in the last row
and that position comes earlier in the scan.
`k = sym(level class [set][ctx][p])`: 3 = end of block; 0 = zero (flag 0); 1 or 2 = non-zero
(flag 1): a raw sign bit follows (1 = positive), then for k = 1 the magnitude is 1, for k = 2 a
magnitude symbol j from model (8×8: class table of 3.2; 4×4: position p) gives
`BASE[j] + raw(BITS[j])` with
`BASE = 2 3 4 5 6 7 8 9 10 12 16 24 40 72 136 264 520 1032 2056`,
`BITS = 0 0 0 0 0 0 0 0 1 2 3 4 5 6 7 8 9 10 11`.

### 3.9 Reconstruction of residuals [verified]
For frame quantiser q (0..31; larger values index past the vendor tables **[unsupported]**):
`d = s16(level << SH[q])`,
`SH = 2 2 2 2 3 3 3 3 3 3 4 4 4 4 4 4 5 5 5 5 5 5 6 6 6 6 6 6 6 6 7 7`.
Inverse transform, first all rows (round 0x200, shift 10, s16), then all columns (round 0x2000,
shift 14, s16). 8-point: `e0 = (x0+x4)·1448`, `e1 = (x0−x4)·1448`, `e2 = 1892x2 + 784x6`,
`e3 = 784x2 − 1892x6`, `o0 = 2009x1 + 1703x3 + 1138x5 + 400x7`, `o1 = 1703x1 − 400x3 − 2009x5 − 1138x7`,
`o2 = 1138x1 − 2009x3 + 400x5 + 1703x7`, `o3 = 400x1 − 1138x3 + 1703x5 − 2009x7`;
`a0 = e0+e2, a1 = e1+e3, a2 = e1−e3, a3 = e0−e2`;
outputs `a0+o0, a1+o1, a2+o2, a3+o3, a3−o3, a2−o2, a1−o1, a0−o0`.
4-point: `e0 = (x0+x2)·2048`, `e1 = (x0−x2)·2048`, `o0 = 2676x1 + 1108x3`, `o1 = 1108x1 − 2676x3`;
outputs `e0+o0, e1+o1, e1−o1, e0−o0`.
Post-scale every output v: `a = M[q]·v + (v > 0 ? 0x80000 : −0x80000)`, result
`s16(a / 2^20)` truncated toward zero, with
`M = 655904 735328 826432 926304 520016 584240 655808 736672 826496 928400 521328 584232 655848
736632 826456 924136 518664 584236 651644 736628 819800 924156 518650 577590 651644 726120 819808
941256 1058922 1155178 668791 747471`.
(Effective step = 2^SH·M/2^20; both transforms are orthonormal inverse DCTs.)
Sample = clamp(prediction + residual, 0, 255); blocks without a cbp bit have zero residual.

### 3.10 Deblocking [verified]
Applied to a copy of the frame used for display only; references stay unfiltered.
Applied when the frame is a P frame, or when `dct_intra` (or `simple`) is set; strength
`s = q` (·2 when dbl_strength). Nothing happens unless s > 10.
`thr = 2s − 16`, `close = (s+5) >> 2`, `T(a, b) = a if |a−b| < close else b`.
Luma uses an 8-pixel grid with runs of 8 samples p0..p7, chroma a 4-pixel grid with runs of 4.
Window anchors at (h + n·bx, h + n·by) (h = n/2) for bx < W/n − 1, by < H/n − 1, raster order;
per window first the n columns (runs going down, edge in the middle), then the n rows (runs going
right). Each run is filtered at most twice; the second pass only if the first applied, using the
updated values. A pass applies when `d = |p_c − p_c+1|` exceeds both `|p_c − p_c−1|` and
`|p_c+1 − p_c+2|` and `d < thr` (c = 3 luma, 1 chroma).
Luma pass (old values on the right side): `n3 = (T(p5,p3) + p4 + p3 + p2 + 2)>>2`,
`n4 = (T(p2,p4) + p4 + p5 + p3 + 2)>>2`, `n2 = (T(n4,p2) + T(n3,p2) + p2 + T(p1,p2) + 2)>>2`,
`n1 = (T(n3,p1) + T(n2,p1) + p1 + T(p0,p1) + 2)>>2`, `n5 = (T(n3,p5) + T(n4,p5) + p5 + T(p6,p5) + 2)>>2`,
`n6 = (T(n4,p6) + T(n5,p6) + p6 + T(p7,p6) + 2)>>2`.
Chroma pass: `n1 = (T(p3,p1) + p2 + p1 + p0 + 2)>>2`, `n2 = (T(p0,p2) + p2 + p3 + p1 + 2)>>2`.

## 4. Output colour conversion [verified]
BGR24 bottom-up, row r of the output = picture row H−1−r; chroma nearest (2×2). Per pixel:
`y' = max(Y−16, 0)`, `yv = (y'·76608) >> 16`, `u = (U−128)·8`, `v = (V−128)·8`;
`R = yv + ((v·13123) >> 16)`, `G = yv + ((u·−3218) >> 16) + ((v·−6686) >> 16)`,
`B = yv + ((u·16591) >> 16)`, each clamped to 0..255 (arithmetic shifts). This is the vendor's
MMX path, which every machine with MMX uses; its scalar fallback rounds slightly differently and
is not specified.

## 5. Vendor implementation constraints (observed)
* The vendor decoder refuses output sizes that are not multiples of 16 (ICDecompress format check).
* The vendor encoder fails on 37×23 (error −2) and ignores the host's quality argument.
* The vendor encoder emits only DCT-intra + 16×16 P macroblocks with quantisers 15–18.

## 6. Not specified
B frames, skip frames (type 3), multiple references, the alternative macroblock layer
(`alt_layer`), the VLC layer (`vlc`, section kind 3), reduced-resolution modes (`scale` 1/2),
wavelets 'a'/'c', skip kind 1, macroblock quantisers above 31.

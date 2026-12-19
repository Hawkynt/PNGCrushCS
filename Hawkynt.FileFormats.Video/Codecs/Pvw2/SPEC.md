# PVW2: Pegasus PICVideo Wavelet 2000

The format as `Pvw2VideoDecoder` and `Pvw2VideoEncoder` implement it. Names and structure here are our own.

## Sources

Rung 2 of the sourcing ladder. No public specification, source code or sample file of PVW2 exists. The vendor driver `pvwv220.dll` (file version 1.0.0.29, ICINFO name "PICVideo Wavelet 2000 Codec") was studied in two ways:

* static analysis of the driver and of the three handler modules stored compressed in its resources (encoder, decoder, resize), which gave this written description;
* black-box runs of the driver under Wine through a Video for Windows host, as encoder and as decoder, which gave the test corpus and the expected outputs.

The code was written from this document. No vendor code, function layout or identifier was carried over. The tables (Appendix A, the quantiser and colour tables, the filter taps) are copied exactly, as constants must be. The driver and its output are not part of the repository: every stream the driver encodes carries its evaluation watermark.

## What is implemented

* Decoder: YUV streams with filter b09 at any chroma class (4:4:4, 4:2:2, 4:2:0, 4:1:0), any level count, per-frame quantisers, key frames, and inter frames of delta methods 1 and 2 with plane types 0 (keep) and 1 (residual pass). Output is top-down BGR24.
* Encoder: key frames only, filter b09, quality 1 to 10 through the driver's own quantiser table, any of the four chroma classes. The extradata matches what the driver writes for the same settings, CRC included.

Refused by name with `NotSupportedException`: RGB mode (colour space 1, output mode 1), 8-bit gray streams, downsampled mode (subsampling bit 1), filters other than b09 (c06, d02, d04, d06, sb9, b09P), band weighting tables, 16-bit output modes 2 to 4, codec versions before 25, encrypted planes, delta rectangles (plane type 2), in-stream header updates (frame flag bit 1), and extradata header versions other than 4.

## Verification

Decoder: every frame of a corpus encoded by the driver itself was decoded by the driver and by `Pvw2VideoDecoder`. Outside the driver's evaluation overlay the two agree on every pixel. The corpus covers sizes 8x8, 16x2, 37x23, 37x24, 38x23, 38x24, 64x48, 96x64, 100x76, 176x144 and 320x240; qualities 1, 3, 4, 5, 6, 8, 10 and custom quantisers; all four chroma classes; and delta methods 1 and 2 over 4- and 6-frame clips, including frames that keep a plane unchanged.

Encoder: streams written by `Pvw2VideoEncoder` were decoded by the driver. Outside the overlay its output equals `Pvw2VideoDecoder`'s on every pixel.

The committed test vector is a stream from `Pvw2VideoEncoder`, never one from the driver. Its expected decode hash was captured from the driver and covers only rows the overlay leaves alone.

## Not verified

* Evaluation marks. The unregistered driver's encoder mixes two lines of text into the picture before coding it, so its streams carry the text and any decoder reproduces it. Its decoder paints the cores of the same glyphs as (192,192,192) over the output. That overlay is not in the stream and is not reproduced here. The registered behaviour (no watermark, no overlay) was never observed.
* Everything listed as refused above. Section 12 gives what static analysis found about it.
* Inputs other than 24-bit RGB and outputs other than 24-bit RGB. The test host drives only those.
* The driver's own decoder hangs or crashes on 4:2:0 streams with an odd width and an odd height, and leaves the last row unwritten for an odd height with an even width. Those pictures are compared only where the driver wrote them.

## 1. Overview

| item | value |
|---|---|
| FourCC | `PVW2` (ICINFO name "PICVideo Wavelet 2000 Codec") |
| Container | Video for Windows. The format is a `BITMAPINFOHEADER`, `biCompression='PVW2'`, followed by extradata (section 4). Frames are opaque packets (section 6). |
| Compressed `biBitCount` | 24, or 8 for 8-bit gray input |
| Transform | 2-D dyadic wavelet (default filter "b09", the CDF 9/7 pair), float32 coefficients |
| Entropy coder | ELS-style binary arithmetic coder with jot-count renormalisation (section 7.2). Zero runs and magnitudes are coded as float bit patterns. |
| Colour | Default: Y, U, V planes, each coded as its own wavelet image. Optional "RGB" mode: one 3-channel wavelet image (section 12). |
| Inter coding | Optional. Method 1 adds residual coefficients to the previous frame's coefficients. Method 2 adds per-plane copy/replace/sub-rectangle signalling (section 6). |

The codec DLL is a thin VfW driver. Coding is done by separate handler modules that are stored compressed inside its resources: one encoder module and one decoder module, plus a resize module used only by the "downsampled" option. Everything in this spec is a property of the bitstream or of the decoder's arithmetic. The module split does not matter.

## 2. Settings (ICM_GETSTATE / ICM_SETSTATE blob, 44 bytes)

The blob holds eleven little-endian u32 fields:

| idx | name | default | range or meaning |
|---|---|---|---|
| 0 | quality | 8 | 1..10. A value below 1 means "custom": the quantisers come from fields 5..7. |
| 1 | keyframe interval | 1 | ≥1. Every n-th frame is a keyframe. |
| 2 | colour space | 2 | 1 = RGB mode (section 12); 2 = YUV 4:2:0 forced; 3 = YUV with the subsampling taken from field 3 |
| 3 | subsampling | 1 | one of 1,2,4,6,8,10,12,14. Bits 2..3 give the chroma class (below). Bit 1 = "downsampled" mode (section 12). |
| 4 | delta method | 1 | 1 or 2. Forced to 0 when the keyframe interval is below 2. |
| 5 | luma quant (custom) | 120 | used only when quality < 1 |
| 6 | chroma quant (custom) | 100 | used only when quality < 1 |
| 7 | chroma minimum (custom) | 0 | |
| 8..10 | filter name | "b09" | NUL-terminated and case-insensitive. Accepted names: B09, SB9, B09P, C06, D02, D04, D06. With "B09P" the encoder refuses the format: GET_FORMAT returns -4, BEGIN returns -2 and COMPRESS returns -100. |

The `dwQuality` member of ICCOMPRESS is not used by the coder. A 2-frame clip encoded with dwQuality 500 and with 10000 gave byte-identical packets.

The DLL normalises the settings before it writes them to the extradata:

* Stored colour-space value = 1 if (colour space == 1 or input bpp == 8), else 3.
* Colour space 2 forces subsampling bits 2..3 to class 2. For YVU9 input it forces class 3.
* Chroma class c = (subsampling >> 2) & 3. Horizontal factor = (1,2,2,4)[c], vertical factor = (1,1,2,4)[c]. This gives 4:4:4, 4:2:2, 4:2:0, and 4:1:0 (4×4).

### 2.1 Quality → quantiser table

The table is selected by quality q (1..10) and by a "chroma table class" k. The luma quantiser is the same for every class:

| q | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 |
|---|---|---|---|---|---|---|---|---|---|---|
| luma quant | 400 | 360 | 320 | 280 | 240 | 200 | 160 | 120 | 80 | 40 |

Chroma quantiser:

| k \ q | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 |
|---|---|---|---|---|---|---|---|---|---|---|
| 0 | 410 | 400 | 390 | 360 | 360 | 310 | 280 | 180 | 90 | 50 |
| 1 | 380 | 380 | 350 | 320 | 320 | 280 | 260 | 170 | 80 | 50 |
| 2 | 320 | 320 | 300 | 270 | 270 | 240 | 210 | 150 | 80 | 50 |
| 3 | 210 | 200 | 190 | 180 | 180 | 160 | 140 | 100 | 60 | 40 |
| 4 | 100 | 100 | 90 | 80 | 80 | 70 | 70 | 50 | 20 | 20 |

Each table row also holds two fixed fields per component: (luma: 0, 5) and (chroma: 2 for k = 0..1 or 0 for k ≥ 2, 5). Both are copied into the extradata settings record.

Choosing k: colour space 2 → k = 3. Colour space 1 → k = 0. Otherwise k depends on (subsampling & ~3): 0 → 1, 4 → 2, 8 → 3, anything else → 4.

Verified against encoder output: q = 1, 3, 5, 6, 8, 10 for luma, and the chroma values for k = 1, 2, 3, 4 at q = 8.

## 3. Input and output formats

Inputs accepted by the encoder:

* RGB24, RGB32, 16-bit 5:6:5 (BI_BITFIELDS) and 16-bit 5:5:5.
* YUY2, UYVY, YV12, IYUV, I420, YVU9. The YUV inputs are refused in RGB mode.
* 8-bit, which needs a gray palette. It gives a 1-plane stream with compressed bpp 8.

Decoder outputs: 8-bit gray, RGB24, RGB32, 565, 555, YUY2, UYVY, YV12, IYUV, I420, YVU9.

Only RGB24 in and RGB24 out were exercised against the DLL (see section 14).

## 4. Extradata (follows the 40-byte BITMAPINFOHEADER)

All values are little-endian u32 unless noted. Offsets are byte offsets from the start of the extradata.

| off | field |
|---|---|
| 0x00 | extradata size − 4 |
| 0x04 | settings record, 64 bytes: +0 0; +4 keyframe interval; +8 stored colour space (1 or 3); +0x0C subsampling (normalised); +0x10 delta method (normalised); +0x14 filter name (16 bytes); +0x24 quality; +0x28 luma fixed field (0); +0x2C 5; +0x30 luma quant; +0x34 chroma fixed field / chroma minimum; +0x38 5; +0x3C chroma quant |
| 0x44 | image width |
| 0x48 | image height |
| 0x4C | input bpp |
| 0x50 | 4 (header version; the decoder rejects 1 and values above 4) |
| 0x54 | length L of the base PIC2 header |
| 0x58 | offset O of the base PIC2 header (172) |
| 0x5C | offset of the U header delta |
| 0x60 | offset of the V header delta. Equal to the end of the U delta when there is no V delta. 0 in RGB mode. |
| 0x64..0x83 | zero |
| 0x84 | copy of the encoder's input BITMAPINFOHEADER (40 bytes) |
| O | base PIC2 header (L bytes). Describes the Y plane, or the single image in RGB mode. |
| … | U header delta, then V header delta (if any) |
| end−4 | CRC-32 of bytes 4..end−5 (everything after the size field and before the CRC), stored big-endian |

The CRC uses the generator 0x04C11DB7. It is MSB-first (non-reflected), the initial value is 0xFFFFFFFF, and there is no final XOR. Running the same CRC from offset 4 to the end, the stored CRC included, gives 0.

The V delta is present only when the delta method is 1 or 2. Otherwise V uses the U header.

### 4.1 Header delta

The delta encodes plane header P against the base header B.

* If the first byte is not 0, the delta bytes are the header itself.
* Otherwise read control bytes c until the delta ends. For each one, copy (c & 63) bytes from B into P, then append the next (c >> 6) literal bytes from the delta. The literals overwrite the same number of bytes of B: the position in B advances by both counts.
* At the end, copy the rest of B.

### 4.2 PIC2 header

The header is "PIC2" followed by packets. Each packet is u8 type, u32 length, then the payload. A length of 0xFFFFFFFF means "the payload runs to the end". That last packet is the image data packet: its start is in the header and the frame's plane bytes are its continuation.

| type | len | content |
|---|---|---|
| 1 | 8 | u16 version (100; must be ≤ 100), u16 flags (bit 4 = encrypted, never set by this encoder), u32 0 |
| 5 | 8 | "WAVE", u16 sub-version 0x6E (must be ≥ 0x69), u16 0 |
| 0x22 | 36 (YUV) or 0x5C (RGB mode) | 4 bytes, u32 0, then one 28-byte record per channel: u16 quant, 9-byte filter name (H), 9-byte filter name (V), u8 skip-levels, u8 levels, 6 zero bytes |
| 0x13 | 16 | u32 0, u8 channels-ish (2), u8 bits (8), u16 width, u16 height, u16 row stride (rounded up to a multiple of 4), u32 0 |
| 6 | 0xFFFFFFFF | data: one byte D (bit 7 = "each plane in a frame starts with a u16 quantiser"; low 7 bits = codec header length, 40 for one channel or 92 for three), then the codec header (4.3) |

### 4.3 Codec header

| off | size | field |
|---|---|---|
| 0 | 2 | magic D1 51 |
| 2 | 1 | version major (27) |
| 3 | 1 | version minor (104). From 27.104 on, quantisers below 0.125 are raised to 0.125. Earlier versions raise anything below 1.0 to 1.0. |
| 4 | 2 | header length |
| 6 | 1 | output mode: 5 = one 8-bit channel; 1 = three channels with float YUV→BGR output (RGB mode); 0 = 1 channel (same as 5); 2..4 = 16-bit outputs |
| 7 | 1 | 0 |
| 8 | 2 | width |
| 10 | 2 | height |
| 12 | 2 | stride (= width) |
| 14 | 26×n | channel record per channel: u8 skip-levels S; u8 levels N; u16 0; u16 quant A; u16 quant B; 5-byte weighting-table name (empty: all band weights 1.0); 1 byte; 6-byte horizontal filter name; 6-byte vertical filter name |

The plane's own dimensions are in the codec header. The image dimensions come from the extradata. The encoder may pad very small images: a 16×2 input is coded as 16×4 and a 2×16 input as 4×16. The decoder crops to the image size.

Levels N is chosen by the encoder from m = min(plane width, plane height): N = 1 if m < 8, 2 if m < 64, 3 if m < 128, otherwise 4. This fits all 30 plane sizes observed, from 4×4 to 320×240. Any N works for decoding. S is 1 for the chroma planes of 4:4:4 and of RGB mode, otherwise 0.

## 5. Plane geometry

* Padded size: PW = W rounded up to a multiple of 2^(N+1), and PH likewise. The coefficient buffer holds PW·PH float32 values and is laid out band by band (5.1).
* At decomposition level ℓ (ℓ = N−1 down to 0) the working region is wℓ = PW>>ℓ by hℓ = PH>>ℓ. It holds four contiguous quarter bands of (wℓ/2)×(hℓ/2), stored row-major with stride wℓ/2. Their order in memory and in the code stream is:
  * Q0: low-pass both ways, the result of the coarser level
  * Q1: vertical-high / horizontal-low
  * Q2: horizontal-high / vertical-low
  * Q3: high both ways
* After synthesis, level ℓ's region holds a row-major wℓ×hℓ image with stride wℓ. That image is Q0 of level ℓ−1.

### 5.1 Band list and scan order

The band list is built as follows:

* The first band is the coarsest low-pass band (PW>>N)×(PH>>N) at offset 0.
* Then, for each level index λ = N down to S+1, append three bands of (PW>>λ)×(PH>>λ) each, placed contiguously after the previous one.
* Each band is cut into horizontal strips of at most 8 rows, top to bottom.

A strip has origin `off`, width w, r rows and stride w. Its positions are numbered 0..w·r−1. Position i maps to column c = i div r and row j = i mod r. If c is odd, j becomes r−1−j: the strip is scanned in vertical snake order. The coefficient address is off + j·w + c.

Strips are numbered consecutively across bands, so one running position counter spans the whole list.

## 6. Frame packet

| off | field |
|---|---|
| 0 | u32 total length − 4 (low 16 bits are significant) |
| 4 | u8 flags: bit 0 = keyframe; bit 1 = a new extradata-style header follows the planes |
| 5 | plane records |

**Keyframes, and every frame when the delta method is 0 or 1.** The frame holds three records, Y then U then V. Each is a u32 length n followed by n bytes of plane data. A gray stream has only Y. RGB mode has one record holding all channels.

**Delta method 2, non-key frames.** Each plane record starts with a type byte:

* 0: keep the previous decoded plane. Nothing else follows.
* 1: u32 n plus n bytes of plane data, decoded as for method 1.
* 2: keep the previous plane, then apply a list of rectangles. The list is a u32 total length followed by entries. Each entry is a u32 entry length, a 6-byte head (u16 x, u16 y, u8 header-delta length h, u8 pad), h bytes of header delta against the plane header, then a code stream. The stream is decoded as a small image and written at (x, y).

Plane data is:

* If bit 7 of byte D is set, a u16 little-endian quantiser Q that replaces quant A for this frame.
* Then a code stream (section 7).

A V header exists only for methods 1 and 2. With method 0 the V plane uses the U header.

Verified against the DLL: methods 0, 1 and 2 (types 0 and 1) on 4- and 6-frame clips. Type 2 (rectangles) was never chosen by the encoder in our clips, so it is unverified.

## 7. Code stream

### 7.1 Markers

A stream is a sequence of segments. Each starts with a marker byte:

* **0x91..0x9F**: an intra pass for the channels whose bit is set in (marker & 15). For codec version ≥ 25 it is followed by two clamp values (`lo`, `hi`), each `width(mode)` bytes little-endian. width(mode) is [1,3,2,2,2,1] for mode 0..5, so mode 5 uses one byte each: 0x00 and 0xFF. The coefficient buffer is cleared and an ELS pass follows.
* **0x81..0x8F**: an inter (residual) pass with the same channel mask and no clamp bytes. The buffer is NOT cleared: it still holds the previous frame's dequantised coefficients, and the decoded values are added to them. An ELS pass follows immediately.
* **0x80**: end of image. **0xA0**: end of stream. **0xA1**: end of segment group. **0x00**: padding/end.
* 0xB1..0xBF and the version-dependent 0x91 parameters exist for other Pegasus wavelet variants. The PVW2 encoder writes only 0x91 or 0x81, followed by 0xA1 0x00.

The ELS pass consumes exactly the bytes its decoder reads (section 7.2). The next marker follows directly after the last byte read.

### 7.2 Binary decoder (ELS)

State:

* `code`: an unsigned integer.
* `jots`: an integer count, 1..256.
* A context array of 2·0x100 + 1 bytes, all 0 at the start of each pass.

Init: code = first byte·256 + second byte; jots = 256.

Renormalisation: whenever jots ≤ 0 after a decision, do jots += 256 and code = code·256 + next byte. Bytes past the end of the data read as 0.

**Adaptive decision with context state s:**

```
m = jots + MPS_STEP[s]
if code < JOT[m]:   jots = m;                    s = NEXT_MPS[s]; bit = 0 (MPS)
else:               code -= JOT[m]; jots += LPS_STEP[s]; s = NEXT_LPS[s]; bit = 1 (LPS)
renormalise
```

**Even-odds decision**: the same, with MPS step −27 and LPS step −38, no state, and threshold JOT[jots − 27].

JOT is indexed from −256 to 256. All tables are in Appendix A.

**Integer at context base b.** Codec version ≥ 25 is assumed here.

```
e = 0; while adaptive(ctx[b+e]) == 1: e += 1         # unary exponent
k = min(e, 1)  (version ≤ 24: min(e, 3))
mant = 0; bitval = 0x400000
for i in 1..k:  if adaptive(ctx[b + e + i*0x7F]) == 1: mant |= bitval;  bitval >>= 1
                (version 23 uses a step of 0x10 instead of 0x7F)
for i in k..min(e,23)-1: if evenodds() == 1: mant |= bitval; bitval >>= 1
return (e << 23) | mant
```

### 7.3 Coefficient pass

Inputs: the band list (5.1), the step size, and a flag `fresh`. For intra passes and for the passes used here the step offset is 1.0.

```
pos = 0
procedure RUN:
    while adaptive(ctx[0]) == 1:
        v = integer(base 1)
        n = trunc( float32_from_bits(v + 0x3F800000) )      # 2^e·(1.mant), truncated
        pos += n
        if v + 0x3F800000 != 0x4B7FFFFF: break               # 0x4B7FFFFF = "escape, continue"
RUN
for each strip (off, w, r) in order:
    while pos < start-of-strip + w*r:   (positions are global; strips are consecutive)
        a = address of pos (section 5.1)
        m = integer(base 0x101)
        mag = float32_from_bits(m + 0x3F800000) + 1.0      # ≥ 2.0
        if evenodds() == 1: coef[a] = float32(coef[a] - mag*step)
        else:               coef[a] = float32(mag*step + coef[a])
        RUN
        pos += 1
```

* `mag*step` and the add/subtract are computed in x87 extended precision and rounded to float32 once, on the store.
* The step is the quantiser Q (frame or header) × 0.125 × the band weight (1.0), and is at least 0.125.

### 7.4 Inter frames (delta methods 1 and 2, type 1)

Each channel keeps its last dequantised coefficient buffer, taken before the inverse transform. A 0x81 pass decodes into a copy of that buffer, adding as in 7.3. The result becomes the new kept buffer and is then inverse-transformed. A 0x91 pass starts from zeros.

Verified bit-exact against the DLL over 6-frame clips with keyframe interval 5 (methods 1 and 2) and a 4-frame clip with keyframe interval 4.

## 8. Inverse transform (filter "b09")

### 8.1 Filter coefficients (float32, exact)

Synthesis low-pass, used on the L samples: g0 = 0.788486004, g±1 = 0.418092012, g±2 = −0.040688999, g±3 = −0.064539.

Synthesis high-pass, used on the H samples: f0 = 0.852698982, f±1 = −0.377402991, f±2 = −0.110624, f±3 = 0.023848999, f±4 = 0.037827998.

We write:

* c1 = g3, c2 = g2, c3 = g1, c4 = g0
* h0 = f4, h1 = f3, h2 = f2, h3 = f1, h4 = f0

All are float32 values. The full built-in filter table is in Appendix B.

### 8.2 One-dimensional synthesis of a line

A line has n low samples L[0..n−1] and n high samples H[0..n−1]. It produces 2n outputs: x[2k] (even) and x[2k+1] (odd).

Mathematically, x is whole-point symmetric about sample 0 and sample 2n−1. That gives L[−1] = L[1], L[n] = L[n−1], L[n+1] = L[n−2], H[−1] = H[0], H[−2] = H[1], H[n] = H[n−2], H[n+1] = H[n−3]. The general terms are:

```
x[2k]   = c4·L[k] + c2·(L[k−1]+L[k+1]) + h3·(H[k−1]+H[k]) + h1·(H[k−2]+H[k+1])
x[2k+1] = c3·(L[k]+L[k+1]) + c1·(L[k−1]+L[k+2]) + h4·H[k] + h2·(H[k−1]+H[k+1]) + h0·(H[k−2]+H[k+2])
```

The exact evaluation decides bit-exactness. X(·) below means x87 extended-precision arithmetic (64-bit mantissa) on float32 inputs. fl(·) rounds to float32.

**Edge outputs** (all X, with intermediate fl as shown):

```
k = 0:   E = c4·L0 + 2(c2·L1);  O = fl((L2+L1)c1 + (L0+L1)c3)
         x0 = fl(E + 2(h1·H1 + h3·H0));   x1 = fl(((H0+H1)h2 + (H2+H1)h0) + h4·H0 + O)
k = 1:   E = (L0+L2)c2 + c4·L1;  O = fl((L0+L3)c1 + (L1+L2)c3)
         x2 = fl(E + ((H0+H1)h3 + (H0+H2)h1));  x3 = fl(((H0+H3)h0 + h4·H1) + (H0+H2)h2 + O)
k = n−2: t = fl(L[n−3]+L[n−1]);  E = c4·L[n−2] + t·c2;  O = fl((L[n−2]+L[n−1])c3 + t·c1)
         even = fl(E + ((H[n−3]+H[n−2])h3 + (H[n−4]+H[n−1])h1))
         odd  = fl(((H[n−3]+H[n−1])h2 + (H[n−4]+H[n−2])h0) + h4·H[n−2] + O)
k = n−1: E = (L[n−1]+L[n−2])c2 + c4·L[n−1];  O = fl((2L[n−1])c3 + (2L[n−2])c1)
         even = fl(E + ((H[n−2]+H[n−1])h3 + (H[n−2]+H[n−3])h1))
         odd  = fl(((2H[n−2])h2 + (2H[n−3])h0) + h4·H[n−1] + O)
```

**n = 2** (the only n < 4 that occurs):

```
k=0: E = c4·L0 + 2(c2·L1); O = fl((L0+L1)c3 + (2L1)c1)
     x0 = fl(E + 2(h1·H1 + h3·H0));  x1 = fl((h2+h0)·(H0+H1) + h4·H0 + O)
k=1: E = (L0+L1)c2 + c4·L1; O = fl((2L0)c1 + (2L1)c3); X = 2H0
     x2 = fl(E + ((H0+H1)h3 + X·h1));  x3 = fl((h2+h0)·X + h4·H1 + O)
```

Here (h2+h0) is itself computed in extended precision.

**Middle outputs (k = 2..n−3).** Each is computed either by the "vector path" in pure float32 with this exact tree:

```
even = fl(fl(fl(fl(fl(L[k−1]+L[k+1])·c2) + fl(L[k]·c4)) + fl(fl(H[k−2]+H[k+1])·h1)) + fl(fl(H[k−1]+H[k])·h3))
odd  = fl( fl( fl( fl(fl(L[k−1]+L[k+2])·c1) + fl(fl(L[k]+L[k+1])·c3) ) + fl(H[k]·h4) )
         + fl( fl(fl(H[k−2]+H[k+2])·h0) + fl(fl(H[k−1]+H[k+1])·h2) ) )
```

(every operation rounded to float32), or by the "scalar path": the general terms in extended precision, rounded once with fl.

Lines are processed in groups of 8 consecutive lines. A group uses the vector path for k = 2 .. 2+8·⌊(n−4)/8⌋−1 when all of these hold:

* the group has 8 lines;
* n − 4 ≥ 8;
* n mod 4 = 0;
* the output stride (in floats) is a multiple of 4.

All other middle k, and all lines of a smaller final group, use the scalar path. (The DLL picks the vector path on SSE-capable CPUs, which includes every machine it was tested on under Wine. Without SSE, everything uses the scalar path.)

When a high band is absent (a skipped level, section 8.4), H is treated as all zeros. This is exact for both paths.

### 8.3 Two-dimensional synthesis of one level ℓ (w = wℓ, h = hℓ)

1. Rows j = 0..h/2−1. Take L = row j of Q0 and H = row j of Q2 (each w/2 long). Synthesise into the temporary T1 stored column-major: output sample x goes to T1[x·(h/2) + j]. Line count h/2, n = w/2, output stride h/2.
2. The same with L = Q1, H = Q3, into T2.
3. Columns x = 0..w−1. Take L = T1[x·(h/2) .. +h/2] and H = T2[same]. Output sample y goes to the region at y·w + x. Line count w, n = h/2, output stride w.

Levels run from ℓ = N−1 down to 0.

### 8.4 Skipped levels

With skip-levels S > 0, the detail bands of levels ℓ < S are not coded (the band list stops early) and are treated as zero. The synthesis still runs down to level 0 at full resolution. No extra scaling is applied.

## 9. Plane to bytes

out = clamp(rint_even(v + 128), lo, hi), where `lo`/`hi` come from the 0x91 marker (0 and 255) and rint_even rounds to nearest, ties to even. The DLL's vector variant (saturating pack of rint(v), plus 128) gives identical results.

Planes are top-down: row 0 is the top image row.

## 10. YUV → BGR24 (decoder output)

Integer tables, 256 entries each, indexed by the byte value t. Each is defined for 16 ≤ t ≤ 240 (16 ≤ t ≤ 235 for Y) and holds the edge value outside that range:

```
Ytab[t] = 0x1008000 + (t−16)·0x129E4               (t clamped to 16..235)
UB[t]: UB[16] = −0xE1CEE0; UB[t+1] = UB[t] + (132130 if t even else 132129)
UG[t] = 0x2BDAB0 − (t−16)·0x643D
VG[t] = 0x5B00E0 − (t−16)·0xD002
VR[t] = −0xB2A8B0 + (t−16)·0x1985D                 (t clamped to 16..240 for U/V)
```

For each pixel:

* B = S(Ytab[Y] + UB[U])
* G = S(Ytab[Y] + UG[U] + VG[V])
* R = S(Ytab[Y] + VR[V])

Here S(v) = clamp((v >> 16) − 256, 0, 255), with an arithmetic shift.

Chroma is replicated by nearest neighbour: pixel (x, y) uses chroma (x div hf, y div vf), where hf, vf are the class factors (section 2).

The output is a bottom-up DIB with rows padded to 4 bytes: the first stored row is image row H−1.

DLL quirks, verified:

* With 4:2:0, an odd height and an even width, the last image row is not written. It keeps whatever the output buffer held.
* With 4:2:0 and odd width × odd height, the DLL decoder hangs (37×23) or crashes (39×25). Encoding works. 4:4:4 at 37×23 decodes fine.
* The DLL decoder failed on 1×1 and 2×16 streams from its own encoder: there was no output.

## 11. Evaluation marks (the DLL is unregistered)

* **Encoder.** It mixes a text watermark into the image content before coding: two lines of small text in roughly the top 11 and bottom 10 rows of a 64×48 frame. It is part of the coded data, so any decoder reproduces it.
* **Decoder.** It overwrites some pixels of the output with exactly (192,192,192). These are text glyph cores inside the same two bands. The pattern depends only on the frame size. It is not part of the bitstream.

The overlay is triggered by a registry-held registration. It is not reproduced by our decoder.

## 12. Parts not verified against the DLL

These were derived statically only, and this implementation refuses them by name.

* **RGB mode** (colour space 1). One wavelet image with three channel records; channels 2–3 have skip = 1. Output mode 1 converts with float coefficients (per pixel, base = Y + 128):
  * byte0 = rint(base − 1.103744·C1 + 1.700623·C2)
  * byte1 = rint(base − 0.2726886·C1 − 0.6468132·C2)
  * byte2 = rint(base + 0.9561707·C1 + 0.62143254·C2)
  
  Each is clamped to the channel's lo/hi. The DLL decoded these streams. Our parser recognises them but does not decode them.
* **Downsampled mode** (subsampling bit 1). All planes are coded at half size (e.g. Y 24×16 for a 48×32 image). The decoder enlarges them with the Pegasus resize operation, which has not been analysed.
* **Filters other than b09** (c06, d02, d04, d06, sb9, b09P). The coefficients are in Appendix B. sb9 uses a separate lifting-style synthesis routine. The others use generic convolution kernels with table-driven symmetric/periodic extension. Extension mode per filter = (first field)/10 for low-pass and (first field)%10 for high-pass:
  * 0: whole-point symmetric
  * 1: half-point symmetric
  * 2: half-point with a shift
  * other: periodic

  The tap order of the generic kernels was not established, so exact rounding is unknown.
* **8-bit gray input/output.** The test host only drives 24-bit RGB, so this was not exercised.
* **Delta method 2, plane type 2** (rectangle updates). Never emitted in our clips.

## 13. Encoder notes (what the DLL's decoder accepts)

To produce a valid stream:

* Build the extradata as in section 4 with a correct CRC.
* For each plane, emit [u16 Q] 0x91 0x00 0xFF, then an ELS pass, then 0xA1 0x00.

The ELS encoder is the exact inverse of 7.2:

* Keep a big-integer `low` and the same `jots`/context state.
* On an MPS decision, only update the state. On an LPS decision, add JOT[jots+MPS_STEP[s]] to `low`.
* On every renormalisation, multiply `low` by 256.
* At the end, write `low` big-endian in exactly 2 + (number of renormalisations) bytes.

Coding a run of n zeros, the mirror of RUN in 7.3:

* If n = 0, emit one MPS on ctx[0].
* Otherwise emit LPS on ctx[0] followed by integer(bits(float32(n)) − 0x3F800000). Do not emit a terminating MPS: the decoder stops after one non-escape length.
* Lengths of 0xFFFFFF or more are first reduced by emitting chunks of [LPS, integer(0x4B7FFFFF − 0x3F800000)] (16777215 each). A remaining 0 is then coded as a single MPS.

Coding a coefficient:

* A magnitude μ = q − 1 (q ≥ 2, q = |c|/step rounded) is coded as integer(bits(float32(μ)) − 0x3F800000).
* The sign is an even-odds decision: 1 means negative.
* The coefficient reconstructs to ±q·step. Values with |c| < 2·step must be coded as zero.

The DLL also accepts:

* a U header given as a delta built from copy runs of up to 63 bytes, each followed by 1..3 literals;
* a header level count different from its own choice.

## 14. Verification summary

See "Verification" at the top of this document.

## Appendix B: built-in filter table

Each filter entry has: extension field, type, length, shifts (a, b), name, partner name, and coefficient arrays lo[] and hi[].

| name | ext | type | len | a | b | partner |
|---|---|---|---|---|---|---|
| c06 | 44 | 4 | 6 | 0 | 0 | – |
| d02 | 44 | 1 | 2 | 0 | 0 | – |
| d04 | 44 | 7 | 4 | 0 | 0 | – |
| d06 | 44 | 4 | 6 | 0 | 0 | – |
| b09 | 2 | 5 | 9 | 4 | 2 | b09P |
| b09P | 10 | 5 | 9 | 2 | 3 | b09 |
| sb9 | 2 | 5 | 9 | 4 | 2 | sb9P |
| sb9P | 10 | 5 | 9 | 2 | 3 | sb9 |

Coefficients, as float32 printed to 9 digits:

* c06 lo: 0.038580779, −0.126969129, −0.077161558, 0.607491612, 0.745687544, 0.226584271
* c06 hi: 0.226584271, −0.745687544, 0.607491612, 0.077161558, −0.126969129, −0.038580779
* d02 lo: 0.707106769, 0.707106769
* d02 hi: 0.707106769, −0.707106769
* d04 lo: 0.482962906, 0.836516321, 0.224143863, −0.129409522
* d04 hi: −0.129409522, −0.224143863, 0.836516321, −0.482962906
* d06 lo: 0.33267054, 0.806891501, 0.459877491, −0.135011017, −0.085441276, 0.035226293
* d06 hi: 0.035226293, 0.085441276, −0.135011017, −0.459877491, 0.806891501, −0.33267054
* b09/sb9 lo: 0.037827998, −0.023848999, −0.110624, 0.377402991, 0.852698982, 0.377402991, −0.110624, −0.023848999, 0.037827998
* b09/sb9 hi: 0.037827998, 0.023848999, −0.110624, −0.377402991, 0.852698982, −0.377402991, −0.110624, 0.023848999, 0.037827998
* b09P/sb9P lo: 0, −0.064539, −0.040688999, 0.418092012, 0.788486004, 0.418092012, −0.040688999, −0.064539, 0
* b09P/sb9P hi: 0, 0.064539, −0.040688999, −0.418092012, 0.788486004, −0.418092012, −0.040688999, 0.064539, 0

For decoding with "b09", the synthesis low-pass is b09P.lo and the synthesis high-pass is b09.hi. Section 8.1 lists their taps.

## Appendix A: probability-coder tables (exact)

JOT[j] for j = -256..256 (513 entries, listed from j = -256 upwards):

```
1 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2
2 2 2 2 2 2 2 2 2 2 2 2 2 2 2 2
2 3 3 3 3 3 3 3 3 3 3 3 3 3 3 3
3 3 3 4 4 4 4 4 4 4 4 4 4 4 4 4
4 5 5 5 5 5 5 5 5 5 5 6 6 6 6 6
6 6 6 7 7 7 7 7 7 7 8 8 8 8 8 8
8 9 9 9 9 9 10 10 10 10 10 11 11 11 11 12
12 12 12 13 13 13 13 14 14 14 15 15 15 15 16 16
16 17 17 18 18 18 19 19 20 20 20 21 21 22 22 23
23 24 24 25 25 26 26 27 27 28 29 29 30 30 31 32
32 33 34 35 35 36 37 38 39 39 40 41 42 43 44 45
46 47 48 49 50 51 52 53 54 55 57 58 59 60 62 63
64 66 67 69 70 72 73 75 77 78 80 82 83 85 87 89
91 93 95 97 99 101 104 106 108 110 113 115 118 120 123 126
128 131 134 137 140 143 146 149 153 156 159 163 166 170 174 178
182 185 190 194 198 202 207 211 216 220 225 230 235 240 246 251
256 262 267 273 279 285 292 298 304 311 318 325 332 339 347 354
362 370 378 386 395 403 412 421 431 440 450 459 469 480 490 501
512 523 535 546 558 571 583 596 609 622 636 650 664 679 693 709
724 740 756 773 790 807 825 843 861 880 899 919 939 960 981 1002
1024 1046 1069 1093 1117 1141 1166 1192 1218 1244 1272 1299 1328 1357 1387 1417
1448 1480 1512 1545 1579 1614 1649 1685 1722 1760 1798 1838 1878 1919 1961 2004
2048 2093 2139 2185 2233 2282 2332 2383 2435 2489 2543 2599 2656 2714 2773 2834
2896 2960 3024 3091 3158 3228 3298 3370 3444 3520 3597 3676 3756 3838 3922 4008
4096 4186 4277 4371 4467 4564 4664 4767 4871 4978 5087 5198 5312 5428 5547 5668
5793 5919 6049 6181 6317 6455 6596 6741 6889 7039 7194 7351 7512 7676 7845 8016
8192 8371 8555 8742 8933 9129 9329 9533 9742 9955 10173 10396 10624 10856 11094 11337
11585 11839 12098 12363 12634 12910 13193 13482 13777 14079 14387 14702 15024 15353 15689 16033
16384 16743 17109 17484 17867 18258 18658 19066 19484 19910 20346 20792 21247 21712 22188 22674
23170 23677 24196 24726 25267 25820 26386 26964 27554 28157 28774 29404 30048 30706 31378 32065
32768 33485 34218 34968 35733 36516 37315 38132 38967 39821 40693 41584 42494 43425 44376 45347
46340 47355 48392 49452 50534 51641 52772 53927 55108 56315 57548 58808 60096 61412 62757 64131
65535
```

MPS_STEP[s] (s = 0..255; added to the jot count on an MPS decision):

```
-27 -27 -27 -27 -27 -15 -9 -7 -23 -5 -17 -5 -15 -27 -3 -12
-20 -3 -9 -17 -27 -3 -9 -15 -23 -3 -8 -15 -20 -27 -1 -1
-1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1
-1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1
-1 -1 -2 -2 -2 -2 -2 -2 -2 -2 -2 -2 -2 -2 -2 -3
-3 -3 -3 -3 -3 -3 -3 -3 -3 -3 -4 -4 -5 -5 -5 -5
-5 -5 -5 -6 -6 -7 -7 -7 -8 -8 -8 -8 -9 -9 -9 -12
-12 -12 -12 -12 -15 -15 -15 -17 -17 -17 -20 -20 -23 -23 -27 -27
-27 -27 -38 -38 -38 -38 -44 -44 -49 -49 -55 -55 -55 -60 -60 -60
-69 -69 -69 -69 -69 -81 -81 -81 -86 -86 -86 -86 -92 -92 -92 -99
-99 -107 -107 -107 -107 -107 -107 -107 -118 -118 -130 -130 -130 -130 -130 -130
-130 -130 -130 -130 -130 -150 -150 -150 -150 -150 -150 -150 -150 -150 -150 -150
-150 -150 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184
-184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184
-184 -184 -184 -184 -184 -184 -38 -49 -60 -86 -130 -44 -60 -81 -130 -38
-55 -81 -130 -49 -69 -130 -38 -60 -107 -55 -107 -44 -92 -81 -60 -27
```

LPS_STEP[s] (s = 0..255; added to the jot count on an LPS decision):

```
-38 -38 -38 -38 -38 -60 -81 -92 -44 -107 -55 -107 -60 -38 -130 -69
-49 -130 -81 -55 -38 -130 -81 -60 -44 -130 -86 -60 -49 -38 -184 -184
-184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184
-184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184 -184
-184 -184 -150 -150 -150 -150 -150 -150 -150 -150 -150 -150 -150 -150 -150 -130
-130 -130 -130 -130 -130 -130 -130 -130 -130 -130 -118 -118 -107 -107 -107 -107
-107 -107 -107 -99 -99 -92 -92 -92 -86 -86 -86 -86 -81 -81 -81 -69
-69 -69 -69 -69 -60 -60 -60 -55 -55 -55 -49 -49 -44 -44 -38 -38
-38 -38 -27 -27 -27 -27 -23 -23 -20 -20 -17 -17 -17 -15 -15 -15
-12 -12 -12 -12 -12 -9 -9 -9 -8 -8 -8 -8 -7 -7 -7 -6
-6 -5 -5 -5 -5 -5 -5 -5 -4 -4 -3 -3 -3 -3 -3 -3
-3 -3 -3 -3 -3 -2 -2 -2 -2 -2 -2 -2 -2 -2 -2 -2
-2 -2 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1
-1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1 -1
-1 -1 -1 -1 -1 -1 -27 -20 -15 -8 -3 -23 -15 -9 -3 -27
-17 -9 -3 -20 -12 -3 -27 -15 -5 -17 -5 -23 -7 -9 -15 -38
```

NEXT_MPS[s] (s = 0..255):

```
5 8 13 20 29 6 7 9 10 11 12 14 15 16 17 18
19 21 22 23 24 25 26 27 28 77 103 114 121 126 30 30
31 32 33 34 35 36 37 38 39 40 41 42 43 44 45 46
47 48 49 50 51 52 53 54 55 56 57 58 59 60 61 62
63 64 65 66 67 68 69 70 71 72 73 74 75 76 77 78
79 80 81 82 83 84 85 86 87 88 89 90 91 92 93 94
95 96 97 98 99 100 101 102 103 104 105 106 107 108 109 110
111 112 113 114 115 116 117 118 119 120 121 122 123 124 125 126
127 128 129 130 131 132 133 133 134 135 136 137 138 139 140 140
141 142 143 144 144 145 146 147 148 148 149 150 151 151 152 153
154 154 155 156 156 157 158 158 159 160 160 161 162 162 163 164
164 165 165 166 166 167 167 168 169 169 170 170 171 171 172 172
173 173 173 174 174 175 175 176 176 176 177 177 178 178 178 179
179 180 180 180 181 181 181 182 182 182 183 183 183 184 184 184
185 185 185 186 186 192 129 133 138 145 156 230 231 232 233 4
235 236 237 239 240 241 3 243 244 246 247 2 249 251 1 255
```

NEXT_LPS[s] (s = 0..255):

```
254 251 246 239 230 1 8 10 2 12 13 15 16 3 18 19
20 22 23 24 4 26 27 28 29 103 114 121 126 130 67 73
73 74 74 74 75 75 75 76 76 76 77 77 77 78 78 78
79 79 79 80 80 81 81 81 82 82 83 83 83 84 84 85
85 86 86 86 87 87 88 88 89 89 90 90 91 92 92 93
93 94 94 95 95 96 97 97 98 99 99 100 101 101 102 103
103 104 105 105 106 107 108 108 109 110 111 111 112 113 114 115
115 116 117 118 119 119 120 121 122 123 124 125 126 126 127 128
129 130 131 132 133 134 135 136 137 138 139 140 141 142 143 144
145 146 147 148 149 150 151 152 153 154 155 156 157 158 159 160
161 162 163 164 165 166 167 168 169 170 171 172 173 174 175 176
177 178 179 180 181 182 183 184 185 186 187 188 189 190 191 192
193 194 195 196 197 198 199 200 201 202 203 204 205 206 207 208
209 210 211 212 213 214 215 216 217 218 219 220 221 222 223 224
225 226 227 228 229 229 133 138 145 156 182 231 232 233 234 235
236 237 238 240 241 242 243 244 245 247 248 249 250 252 253 255
```

# FastCodec 1.0 (FCKK) — specification

Tracking: [#1539](https://github.com/Hawkynt/PNGCrushCS/issues/1539).
Status: decoded (`FastCodecVideoDecoder`, both stream modes) and encoded (`FastCodecVideoEncoder`, the two lossless settings). The encoder's packets are byte-for-byte what the vendor codec writes for the same picture, apart from four trailing bytes the vendor never writes.

## Sources and provenance

- Vendor: VideoSoft.org FastCodec 1.0 beta, `fastcodec.dll` (2006-07-31), a VfW codec registered for FourCC `FCKK`. No source is published and no licence permits taking the code.
- Rung 2 of the sourcing ladder: the DLL was analysed statically (Ghidra headless decompilation) to write this specification. No decompiler output, identifiers or code structure were carried into the implementation; it was written from the prose below. The same DLL, run under Wine through a minimal VfW host that calls `DriverProc` directly, was the oracle for everything stated here.
- Earlier betas (0.1, 0.2) use incompatible bitstreams without the format bytes described below and are not covered.

## Overview

- Every frame is intra-coded and carries `AVIIF_KEYFRAME`; the vendor ignores the previous frame.
- The picture is cut into fixed blocks. Per block and channel the encoder sends the block minimum and range (max - min), each as a Huffman-coded difference to the previous block of the same channel, then the sixteen offsets (sample - min) packed as one base-(range+1) number, or with a fixed bit width for some radices.
- Two stream modes:
  - **Mode 0, lossless RGB**: 4x4 blocks, three channels from a reversible RGB transform. RGB24 or RGB32 input.
  - **Mode 1, YUV 4:2:2**: 8x4 blocks, four channels (left luma 4x4, right luma 4x4, U, V). Used for YUY2/YVYU/UYVY input, coded losslessly, and for the vendor's lossy ("visually lossless") RGB setting, which first converts RGB to 8-bit YUV 4:2:2.
- "Preview" is a decoder display option of the vendor (each block painted as `min + range / 2`), not a stream variant. It is not implemented.

## Stream format

A 40-byte BITMAPINFOHEADER (`biSize = 202`, `biPlanes = 1`, `biBitCount` = the input depth 24, 32 or 16, `biCompression = 'FCKK'`, all other fields zero; the vendor uses `abs(biHeight)` and does not flip) followed by 162 bytes, little-endian:

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 1 | version major = 1 |
| 1 | 1 | version minor = 0 |
| 2 | 4 | mode: 0 = lossless RGB, 1 = YUV 4:2:2 |
| 6 | 4 | encoder input `biCompression`: 0 for RGB, else the input FourCC (`YUY2`, ...) |
| 10 | 4 | encoder input `biBitCount` (24, 32, 16) |
| 14 | 128 | 64 x u16: tables T0..T3 of 16 entries, interleaved: for i = 0..15, T0[i], T1[i], T2[i], T3[i] |
| 142 | 20 | zero |

T0 is the luma-minimum table, T1 luma-range, T2 chroma-minimum, T3 chroma-range ("chroma" is every channel that is not luma: R-G and B-G in mode 0, U and V in mode 1). The vendor encoder always writes the defaults (DLL tables at 0x10026250, 0x10026270, 0x10026290, 0x100262B0):

    T0 = T1 = 100, 180, 150, 120, 90, 50, 36, 34, 32, 30, 28, 24, 18, 16, 12, 10
    T2 = T3 = 130, 180, 120, 100, 90, 70, 50, 45, 40, 35, 30, 25, 20, 15, 10, 5

The vendor decoder builds its Huffman codes from the tables in the stream (streams with other tables decode correctly in it), so a decoder must not assume the defaults. Offsets 6 and 10 are informational for the vendor; this decoder uses offset 6 to choose its output (below). The vendor accepts any version from 1.0 up. RGB input is identified by `biCompression` 0 or `RGB2`; YUV input by `YUY2`, `YUNV`, `V422`, `YUYV` (Y0 U Y1 V), `YVYU` (Y0 V Y1 U), `UYVY`, `Y422`, `UYNV` (U Y0 V Y1).

## Size rules

| Input | Vendor setting | Mode | Required size |
| --- | --- | --- | --- |
| RGB24 / RGB32 | lossless | 0 | width % 4 == 0, height % 4 == 0 |
| RGB24 / RGB32 | lossy | 1 | width % 8 == 0, height % 4 == 0 |
| YUV 4:2:2 | any | 1 | width % 8 == 0, height % 4 == 0 |

There is no padding or cropping; the vendor refuses other sizes (`ICERR_BADFORMAT`). Its readme claims width % 4 suffices for YUV, but YUY2 4x4 and 12x4 are rejected. The smallest picture is one block.

## Pixel layout and block order

Codec rows are numbered from the **bottom of the picture upward**: for a bottom-up RGB DIB codec row k is memory row k; for top-down YUV it is memory row `height - 1 - k`. Blocks are visited in raster order over the block grid in codec-row space (block row 0 holds the bottom four picture rows). Inside a block, sample index `i = 4 * r + c` with r = 0..3 the codec row inside the block (0 = lowest) and c = 0..3 the column.

**Mode 0.** For each pixel (bytes B, G, R; the fourth byte of RGB32 is ignored), with `/` the C division that truncates toward zero:

    C1 = R - G        C2 = B - G        Y = G + (C1 + C2) / 4

Channels per block in this order: Y (luma codes), C1, C2 (chroma codes). Inverse, modulo 256 on the final bytes: `G = Y - (C1 + C2) / 4`, `R = C1 + G`, `B = C2 + G`.

**Mode 1.** Per codec row r of an 8-pixel-wide block: the luma of pixels 0..3 goes to `Y0[4r..4r+3]`, of pixels 4..7 to `Y1[4r..4r+3]`, the four chroma pairs to `U[4r..4r+3]` and `V[4r..4r+3]`. Channels per block: Y0, Y1 (luma codes), U, V (chroma codes), each with its own prediction state. YUV input is coded as its bytes. Lossy RGB input is converted per horizontal pixel pair (sB = B0 + B1 etc., `>>` arithmetic, no clamping needed):

    U  = ((112 * sB -  74 * sG -  38 * sR + 256) >> 9) + 128
    V  = ((112 * sR -  94 * sG -  18 * sB + 256) >> 9) + 128
    Ya = ((129 * G0 + 66 * R0 + 25 * B0 + 128) >> 8) + 16
    Yb = ((129 * G1 + 66 * R1 + 25 * B1 + 128) >> 8) + 16

Decoding to RGB, per pixel with its luma y and the pair's u, v, clipping to 0..255:

    t = (y - 16) * 298
    R = clip((t + 409 * (v - 128) + 128) >> 8)
    G = clip((t - 100 * (u - 128) - 208 * (v - 128) + 128) >> 8)
    B = clip((t + 516 * (u - 128) + 128) >> 8)

## Bit packing and packet

The payload is a sequence of 32-bit words stored little-endian; fields are written most significant bit first (the stream's first bit is bit 31 of word 0). After the last block the pending bits are written left-aligned into one more word, which is written even when nothing is pending. The vendor's reported packet length is that many words **plus 4 bytes** it never writes (their content is whatever its buffer held); this encoder writes zeros there. A decoder must tolerate reading up to two words past the last meaningful bit. There is no frame header, frame type or checksum; every frame starts with all channel states at zero.

## Block coding

Per channel and block, with 16 samples `s[0..15]` and the channel's state (prevMin, prevRange), both 0 at the start of each frame:

    mn = mx = s[0]; pmin = pmax = 0
    for i in 1..15:  if s[i] > mx: mx = s[i], pmax = i   elif s[i] < mn: mn = s[i], pmin = i
    range = mx - mn;  d[i] = s[i] - mn
    write MINCODE(mn - prevMin), then RANGECODE(range - prevRange)
    if range == 0:      nothing more
    elif range < 16:    DIGITS(d[0..15], radix range + 1)
    else:               t = PAIR(pmin, pmax); d[pmin] = d[first(t)]; d[pmax] = d[second(t)]
                        write (pmin << 4) | pmax as 8 bits; DIGITS(d[0..13], radix range + 1)
    prevMin = mn; prevRange = range

For range >= 16 the minimum (offset 0) and maximum (offset range) are implied by their positions, so only 14 offsets are sent; the offsets at positions 14 and 15 are moved into the minimum's and maximum's slots. PAIR (DLL table at 0x10026340, 256 bytes indexed by `(m << 4) | M`) is `0x00` when m == M (never used), `0xFE` (positions 15, 14) when m == 15 or M == 14, and `0xEF` (positions 14, 15) otherwise, so that no slot is overwritten before it is read. The decoder reverses it: after the 14 digits, `buf[first] = buf[m]; buf[second] = buf[M]; buf[m] = 0; buf[M] = range`, in that order, then adds mn to every offset.

## Huffman codes

Each table defines a code over signed differences; the magnitude alphabet has n = 256 entries for the luma tables and 512 for the chroma tables.

1. Probabilities, IEEE doubles in this order: `p[k] = T[k] / 1000.0` for k < 16; `p[k] = (double)(1000 - sum(T)) / (double)((n - 16) * 1000)` for the rest.
2. The tree is built with a binary min-heap that reproduces the vendor's standard-library priority queue, because ties are broken by heap position:
   - push(x): append; hole = last; while hole > 0 and `heap[parent].p > x.p`: move the parent down; place x.
   - pop(): take the root; move the last element out; walk the hole down from the root, at each step to child `2h + 2`, or to `2h + 1` if `heap[2h+1].p < heap[2h+2].p`, while that child exists among the remaining elements; if only a left child remains at the end, move into it; then sift the former last element up from the hole as in push.
   - Push leaves 0..n-1 in order. Repeat: a = pop(), b = pop(), new node with p = b.p + a.p, first child a, second child b; stop when the heap is empty (the new node is the root), else push it.
3. Codes: from the root the first child appends a 1, the second a 0.
4. Difference 0 uses magnitude 0's code. For k >= 1, `+k` is magnitude k's code followed by 0, `-k` the same followed by 1.

With the default tables the longest code is 13 bits (luma) and 15 bits (chroma); for example luma 0 = `101`, +1 = `0000`, -1 = `0001`; chroma 0 = `010`, +1 = `0000`, -1 = `0001`. The vendor decoder resolves codes through a 16-bit lookahead, so every code must be at most 16 bits; tables that give longer codes (for example ones that leave no probability for the magnitudes past the table, or all zeros) crash or corrupt it.

## Offsets: packing N digits in radix r

N = 16 (range < 16, r = 2..16) or N = 14 (range >= 16, r = 17..511).

Fixed-width radices write each digit with k bits, d[0] first (DLL table at 0x10026440, u32[512]):

| k | radices |
| --- | --- |
| 1 | 2 |
| 2 | 4 |
| 3 | 8 |
| 4 | 16 |
| 5 | 31, 32 |
| 6 | 62 to 64 |
| 7 | 123 to 128 |
| 8 | 246 to 256 |
| 9 | 491 to 511 |

Every other radix is packed enumeratively: `V = sum(d[i] * r^i)` (d[0] least significant) in B bits, B being the bit length of `r^N - 1`. V is written as its lowest 32 bits as one field, then the next 32 bits, and so on, then the remaining `B mod 32` most significant bits as one field. The decoder reads the fields in the same order and takes digits by repeated division. Fourteen digits of radix 511 need 126 bits; this implementation uses 128-bit integers.

## What is refused

- Decoder: a stream without the 162 format bytes (the 0.x betas), version below 1.0, a mode other than 0 or 1, a frequency table whose codes exceed 16 bits, a width or height that is not positive or not a whole number of blocks, more than 2^26 pixels (all before allocating). In a packet: a block whose minimum and range leave the channel's sample range (0..255 for luma and for mode 1 chroma, -255..255 for R-G and B-G), a pair byte with both positions equal, offsets that do not fit their radix, and a packet that ends before its last block. The vendor checks none of these.
- Encoder: sizes that are not a whole number of blocks for the chosen mode, more than 2^26 pixels, YUV streams fed anything but `Yuv422P8`, RGB streams fed a picture that cannot be converted to 8-bit RGB without loss.

## This implementation

- Decoder output: mode 0 as `Rgb24`; mode 1 with an RGB input field (0 or `RGB2`) as `Rgb24` through the formulas above, which is the vendor's own RGB24 decode; mode 1 with a YUV input field as the native `Yuv422P8` samples, without a colour matrix. A negative height is taken by its magnitude without flipping.
- Encoder: a stream requesting 16 bits per pixel is coded in mode 1 from `Yuv422P8` and records `YUY2`, 16 bits as its input; any other request in mode 0, recording 32 bits when asked for and 24 otherwise. The lossy RGB setting is read but not written: mode 0 is the codec's own lossless RGB mode, and the lossy setting would only add loss. The default tables are written and every packet is a key frame.

## Verification

- Oracle runs (vendor DLL under Wine, synthetic pictures from a 32-bit LCG; 234 clips, 252 frames) checked the specification itself: stream format bytes 234/234 identical; packets 252/252 identical apart from the four unwritten bytes; 924/924 vendor decodes reproduced across RGB24/RGB32 for mode 0 and RGB24/RGB32/YUY2/YVYU/UYVY for mode 1; the vendor decoder read packets written from this specification identically to its own; 10/10 decodes with non-default tables agreed; 10/10 illegal sizes were refused as described. All 16-digit radices and 486 of the 495 14-digit radices occurred.
- Pinned in `FastCodecVideoCodecTests`: the SHA-256 of eleven vendor packets that the encoder reproduces (RGB24 4x4, 20x8, 64x48 twice, 320x240 twice; RGB32 64x48 with a random fourth byte; YUY2 8x4, 64x48, 320x240; YVYU 16x4; UYVY 24x12), the SHA-256 of three vendor stream formats, two lossy vendor packets with the SHA-256 of the vendor's RGB24 decode, and one packet with non-default tables with the SHA-256 of the vendor's decode.
- Not verified: the vendor has a second (MMX-era) encoder path selected by CPU detection that the oracle did not run separately; negative heights; the `RGB2` alias (static analysis only). No real FastCodec clip was found, so none was compared.

# Alparysoft Lossless Codec (`ASLC`)

## Sources

| Source | Rung | Used for |
| --- | --- | --- |
| `aslcodec_vfw.dll` 1.6.839.040311, MD5 `608af234a6ea4d90cdc7246af5f3f29a`, from the [binary archive](https://samples.ffmpeg.org/drivers32/newcodecpack/) | 2 | Static analysis with the Ghidra headless analyzer to write this specification; the vendor encoder run under Wine as a black-box oracle. No code, decompiler output or identifiers were carried over. |
| [`real_time.avi` and `max_compres.avi`](https://samples.ffmpeg.org/V-codecs/ASLC/) | real files | The two coders of one source clip, used to cross-check each other (not committed). |
| [MultimediaWiki](https://wiki.multimedia.cx/index.php/Alparysoft_lossless_codec), [Kostya's notes](https://codecs.multimedia.cx/2015/03/some-notes-on-lossless-video-codecs/) | 4 | Mode names; "median prediction plus Huffman". |

No licence-compatible source exists (FFmpeg, librempeg and NihAV have none), so rungs 1 and 3 do not
apply.

## Stream header

The codec private data is the 1084-byte `BITMAPINFOHEADER` the codec writes: the 40-byte header,
1024 unused bytes, then a 20-byte codec header at offset `0x428` from the start of the
`BITMAPINFOHEADER` (offset 1024 when only the bytes after the 40-byte header are available).
All values are little-endian.

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | Signature `0xDEADDEAD` |
| 4 | 4 | Version; the codec accepts values below 4 and writes 3 |
| 8 | 4 | Source FourCC: `RGBY` (RGB24), `RGBa` (RGB32), `RGB8` (grey), `YUY2`, `YUYV`, `YVYU`, `UYVY`, `YV12`, `I420` |
| 12 | 1 | Bit 0: prediction. Bit 1: interlace correction. Bit 2: RGB decorrelation |
| 13 | 1 | Prediction algorithm; only 0 (median) exists |
| 14 | 1 | Bit 0: entropy coding on |
| 15 | 1 | Entropy coder: 0 = LZW, 3 = Huffman |
| 16 | 1 | Coder parameter: LZW code width limit, 1 = 12 bits, 2 = 16 bits. Huffman ignores it |
| 17 | 3 | Unused; the encoder leaves stack contents here |

The codec accepts only widths that are a multiple of 8 and even heights. Anything else is refused
before any allocation.

## Frame layout

A frame has no header and is always a key frame. It is three plane records, one after the other.
The plane sizes depend on the source FourCC:

| Source | Plane 0 | Plane 1 | Plane 2 | Row order |
| --- | --- | --- | --- | --- |
| `RGBY` with decorrelation | G | B−G | R−G | bottom-up |
| `RGBY` without decorrelation | G | B | R | bottom-up |
| `RGBa` with decorrelation | B−G | G | R−G | bottom-up |
| `YUY2`, `YUYV` | Y (w×h) | U (w/2×h) | V (w/2×h) | top-down |
| `YV12` | Y (w×h) | V (w/2×h/2) | U (w/2×h/2) | top-down |

Differences are modulo 256. RGB32 alpha is not coded. Each plane record is either `w×h` raw bytes
(entropy coding off) or one coder record. The bytes a coder record produces are the plane's
*residuals*.

### Huffman record (coder 3)

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | Symbol count *n* (the plane's pixel count) |
| 4 | 4 | Bit count *b* |
| 8 | 256 | Weight of each byte value, 0 to 255 |
| 264 | ⌈b/8⌉ | Code bits |

The record occupies `264 + ⌈b/8⌉` bytes. The code bits are read in 32-bit little-endian words,
most significant bit first. Decoding stops after *n* symbols or *b* bits, whichever comes first.
When the last word is not complete, the decoder still reads four bytes, taking the rest from
whatever follows (the next plane record, or zero bytes past the end of the packet).

**Encoder defect.** The vendor encoder writes only the first ⌈(b mod 32)/8⌉ bytes of the final
partial word. In a little-endian word those are the low-order bytes. The bits it actually holds
are in the high-order bytes, so they are lost. As a result the last few pixels of each plane (at
most 18 in the corpus) cannot be recovered by any decoder, the vendor's included. This decoder
reproduces the vendor's reading exactly. This package's encoder pads the code bits to a whole
word, so its output survives the vendor decoder too.

**Tree construction.** These rules decide the tie-breaking, and they must be followed exactly:

1. Make 256 leaves, one per byte value, each with its weight.
2. Sort them by weight, ascending. The sort is stable, so equal weights keep byte-value order.
3. Drop leaves from the front while they weigh 0, but never drop the second-to-last leaf. If only
   one value has a nonzero weight, a zero-weight leaf is therefore kept beside it.
4. Repeat:
   - Take the first two *unmerged* nodes in list order. If there are fewer than two, stop.
   - Make a parent: left child = the first node, right child = the second, weight = their sum.
     Mark both children as merged.
   - Insert the parent before the first list node (merged or not) whose weight is greater than or
     equal to the parent's weight. If there is none, append it.
   - If that first node is the list head, the parent is linked in before the head but the head
     does not move. A table of all zero weights produces this case and makes the vendor decoder
     fault, so it is refused.
5. The last parent made is the root. A 0 bit goes to the left child, a 1 bit to the right.

**Weights.** The encoder counts each residual value. If the largest count exceeds 255, every
count is divided (integer division) by `max(1, largest ÷ 255)`. A result of 0 from a nonzero count
becomes 1, and results are capped at 255.

### LZW record (coder 0)

- Variable-width codes, packed most significant bit first into bytes.
- Code 256 is *clear*, code 257 is *end*, and the first free code is 258.
- Codes start 9 bits wide. The width limit is 12 or 16 bits, from the coder parameter.
- A new entry (previous code + first byte of the current string) is added only while the next free
  code is at most `2^width − 1`. After an entry is added, if the next free code equals
  `2^width − 1` and the width is below the limit, the width grows by one.
- After *clear*, and at the start of the record, the next code is a literal byte. It must be below
  256.
- A code equal to the next free code is the usual "previous string + its first byte" case.
- The record ends at *end*. It occupies the bytes up to and including the one holding the last bit
  of *end*.

### Residual buffer

The decoder keeps one residual buffer of the largest plane's size for the whole stream, initially
zero. A coder record that yields fewer symbols than the plane has leaves the rest of the buffer
as it was (from the previous plane). More symbols than the plane has are refused.

### Prediction (median, prediction bit set)

Each plane is rebuilt in a buffer that has one zero row above it and one zero column to its left.
For each pixel, with left *a*, top *b* and top-left *c*:

- the prediction *p* is `min(a,b)` if `c ≥ max(a,b)`;
- otherwise `max(a,b)` if `c ≤ min(a,b)`;
- otherwise `a + b − c`.

The pixel is `p − residual + 128` (mod 256). The encoder's residual is `p − pixel + 128`.

The DLL's non-SSE C path omits the +128 here. Its RGB24 colour conversion also takes the B and R
planes in the opposite order. Both observed bitstreams (the corpus files and black-box encodes)
follow the SSE path described above, which is the default on any CPU with SSE. The C-path
variant is not supported.

Without the prediction bit the residuals are the plane samples. This case is from static analysis
only and was not observed in any stream.

### Interlace correction (static analysis only)

RGB output row *y* takes plane row `h/2 + y/2` when *y* is even and `y/2` when *y* is odd. No
stream with this bit was available. For YUV sources the bit is refused.

## What this package does

- **Decoder:** `RGBY` (with or without decorrelation, with or without interlace) and `RGBa` with
  decorrelation are decoded to top-down `Bgr24`. `YUY2`/`YUYV` decode to `Yuv422P8`, and `YV12`
  to `Yuv420P8`. Both coders and raw planes are supported.
- **Encoder:** writes the vendor's default "real-time" configuration: `RGBY`, prediction,
  decorrelation, Huffman, coder parameter 1. It accepts widths that are a multiple of 8 and even
  heights.
- **Refused by name:** `RGB8`, `YVYU`, `UYVY` and `I420` sources (no verified plane mapping),
  `RGBa` without decorrelation, interlace correction for YUV sources, prediction algorithms other
  than 0, coders other than 0 and 3, an LZW coder parameter other than 1 or 2, versions of 4 and
  above, a wrong signature, geometry the codec refuses, and records that are truncated or exceed
  the plane.
- **Watermark:** an unregistered vendor DLL overlays a logo on its decoded output. The logo is not
  in the bitstream.

## Verification

- All 95 frames of `max_compres.avi` (LZW, 16-bit) and `real_time.avi` (Huffman) decode with
  every record consuming its packet exactly. The two files agree pixel for pixel, apart from the
  Huffman tail pixels the encoder defect destroys (at most the last 18 samples of a plane).
- Vendor encoder under Wine (black box, default settings) for RGB24 40×18, 24×10, 16×8 and 64×48,
  RGB32 32×16, YUY2 32×16 and YV12 32×16. Decoding its packets reproduces the input exactly,
  apart from the destroyed tail samples. The weight tables this package computes equal the
  vendor's.
- The vendor decoder could not be run: the host needs the format file through an environment
  variable, and that invocation was not permitted. Decoded output is therefore not compared with
  the vendor decoder.

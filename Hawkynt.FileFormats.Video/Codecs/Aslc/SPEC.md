# Alparysoft Lossless Codec (`ASLC`)

## Sources

| Source | Rung | Used for |
| --- | --- | --- |
| `aslcodec_vfw.dll` 1.6.839.040311, MD5 `608af234a6ea4d90cdc7246af5f3f29a`, from the [binary archive](https://samples.ffmpeg.org/drivers32/newcodecpack/) | 2 | Static analysis with the Ghidra headless analyzer to write this specification; the vendor encoder and decoder run under Wine as black-box oracles. No code, decompiler output or identifiers were carried over. |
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
| 8 | 4 | Source FourCC: `RGBY` (RGB24), `RGBa` (RGB32), `RGB8` (8-bit, greyscale), `YUY2`, `YUYV`, `YVYU`, `UYVY`, `YV12`, `I420` |
| 12 | 1 | Bit 0: prediction. Bit 1: interlace correction. Bit 2: RGB decorrelation |
| 13 | 1 | Prediction algorithm; only 0 (median) exists |
| 14 | 1 | Bit 0: entropy coding on |
| 15 | 1 | Entropy coder: 0 = LZW, 3 = Huffman |
| 16 | 1 | Coder parameter: LZW code width limit, 1 = 12 bits, 2 = 16 bits. Huffman ignores it |
| 17 | 3 | Unused; the encoder leaves stack contents here |

The codec accepts only widths that are a multiple of 8 and even heights. Anything else is refused
before any allocation.

## Frame layout

A frame has no header and is always a key frame. It is one plane record per plane, one after the
other: three planes, or one for `RGB8`. The planes depend on the source FourCC:

| Source | Plane 0 | Plane 1 | Plane 2 | Row order |
| --- | --- | --- | --- | --- |
| `RGBY` with decorrelation | G | B−G | R−G | bottom-up |
| `RGBY` without decorrelation | G | B | R | bottom-up |
| `RGBa` with decorrelation | B−G | G | R−G | bottom-up |
| `RGBa` without decorrelation | B | G | R | bottom-up |
| `RGB8` | samples | — | — | bottom-up |
| `YUY2`, `YUYV` | Y (w×h) | U (w/2×h) | V (w/2×h) | top-down |
| `UYVY` | Y (w×h) | see below (w/2×h) | (w/2×h) | top-down |
| `YVYU` | Y (w×h) | V (w/2×h) | U (w/2×h) | top-down |
| `YV12` | Y (w×h) | V (w/2×h/2) | U (w/2×h/2) | top-down |
| `I420` | Y (w×h) | U (w/2×h/2) | V (w/2×h/2) | top-down |

The packed and planar YUV sources take their chroma planes in memory order: the first chroma sample
in memory becomes plane 1. The decorrelation bit is ignored for YUV and `RGB8` sources (the vendor
encoder sets it anyway).

**`UYVY` disagreement.** The vendor encoder fills plane 1 from the U byte of `UYVY` input, but the
vendor decoder writes plane 1 to the V byte of its `UYVY` output, so a vendor round trip swaps U and V.
This package follows the decoder: plane 1 is V. A stream written by the vendor encoder therefore
decodes with swapped chroma here exactly as it does in the vendor decoder.

**`RGB8`.** The samples are coded as they are; the palette is not in the stream (VfW hands it to the
decoder separately), so this package treats the samples as grey levels.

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

**Without the prediction bit** the residuals are the plane samples, but the vendor decoder places
them one row too high: decoded row *r* takes coded row *r*+1, and the last row is zero (rows counted
in coding order, before interlace correction). No stream can therefore decode losslessly without
prediction. This decoder reproduces that reading; the encoder never writes such a stream. The vendor
encoder's own behaviour here was not observed (its options live in the registry).

### Interlace correction

Interlace correction codes one field in each half of a plane. With rows counted in the plane's memory
order (bottom-up for RGB and `RGB8`, top-down for YUV):

- RGB and the packed 4:2:2 sources: row *y* is coded row `h/2 + y/2` when *y* is even and `y/2` when
  it is odd, in every plane.
- `YV12` and `I420`: luma row *y* is coded row `h/2 + y/2` when *y* is odd and `y/2` when it is even;
  the chroma planes are not reordered.
- `RGB8` with interlace makes the vendor decoder fault, so it is refused.

## What this package does

- **Decoder:** every source FourCC, coder and option the codec defines. RGB sources decode to
  top-down `Bgr24` (RGB32 alpha is not coded), `RGB8` to top-down `Gray8`, the 4:2:2 sources to
  `Yuv422P8` and the 4:2:0 sources to `Yuv420P8`.
- **Encoder:** every source, all three coders (Huffman, LZW with 12- or 16-bit codes, raw), with or
  without decorrelation and interlace correction, chosen with `AslcEncoderOptions`. The default is
  the vendor's "real-time" configuration: `RGBY`, prediction, decorrelation, Huffman, coder
  parameter 1. The LZW encoder emits a clear code before the dictionary fills. RGB sources take any
  picture that converts to 8-bit RGB without loss; `RGB8` takes `Gray8`, the YUV sources take
  `Yuv422P8` or `Yuv420P8` as they are.
- **Refused by name:** source FourCCs outside the nine above; prediction algorithms other than 0;
  coders other than 0 and 3; an LZW coder parameter other than 1 or 2; versions of 4 and above; a
  wrong signature; `RGB8` with interlace correction; geometry the codec refuses; records that are
  truncated or exceed the plane. The encoder also refuses to write without prediction (see above).
- **Watermark:** an unregistered vendor DLL overlays a 32×32 logo on its decoded output (RGB, `YUY2`
  luma, `YV12`/`I420`/`RGB8` samples; not on `UYVY` and `YVYU`). The logo is not in the bitstream.

## Verification

The vendor driver was run under Wine in the black-box VfW host (`ICCompress`/`ICDecompress`, no registry
settings, so the vendor encoder always used its defaults). The unregistered DLL's 32×32 logo is excluded
from every comparison below; nothing else is.

- **Corpus.** All 95 frames of `max_compres.avi` (LZW, 16-bit) and `real_time.avi` (Huffman) decode
  with every record consuming its packet exactly, and the two files agree except for the Huffman tail
  samples the vendor encoder destroys (at most the last 18 samples of a plane). The first three packets
  of each were also decoded by the vendor decoder: identical to this decoder, except for those tail
  samples of the last plane, which the vendor reads from whatever memory follows the packet (here the
  host's next packet), while this decoder reads zeros.
- **Vendor encoder → this decoder.** Default settings, black box: RGB24 (40×18, 24×10, 16×8, 64×48),
  RGB32 32×16, YUY2, UYVY, YVYU, YV12 and I420 at 32×16. Decoding reproduces the input exactly apart
  from the destroyed tail samples (and the UYVY chroma swap described above), and this package's weight
  tables equal the vendor's. For UYVY and YVYU the result is byte for byte what the vendor decoder
  outputs, tails included. RGB8 input makes the vendor encoder fault without a palette, which the host
  cannot supply, so no vendor RGB8 stream was observed.
- **This encoder → vendor decoder.** Every source layout with every coder (Huffman, LZW 12 and 16, raw),
  with and without decorrelation and interlace correction, two frames of 96×48: the vendor decoder
  reproduces the input exactly. LZW streams that clear the dictionary (320×240 noise with 12-bit codes,
  19 clears per plane; 640×480 noise with 16-bit codes, 3 clears per plane) also decode exactly. The SHA-256 of fifteen of these packet streams is pinned in the
  tests. Hand-made raw streams established the plane orders of RGB32 without decorrelation and of every
  YUV source, the interlace mappings, and the row shift without prediction.
- **Not verified:** the vendor encoder's own output for options other than its defaults (no
  prediction, interlace, LZW, raw), because those settings live in the registry, and the vendor's RGB8
  encoder (see above). The non-SSE C path of the DLL was not exercised.

# Luna Lossless Video Codec (LR1A, LY1A) — specification

Tracking: [#1543](https://github.com/Hawkynt/PNGCrushCS/issues/1543).
Status: decoded and encoded (`LunaVideoDecoder`, `LunaVideoEncoder`). Packets written here are byte-for-byte what the vendor codec writes for the same picture, apart from the padding samples described below.

## Sources and provenance

- Vendor distribution `luna102.zip` (Luna 1.02, 2009-03-15, 68,405 bytes), from [Vector](https://www.vector.co.jp/download/file/winnt/art/fh474363.html). Contents: `lunar.dll` (LR1A, 73,728 bytes, SHA-256 `f34593394c9e6305be7eb2f3d35fde594cc926e8f62a3aaab781ac2d85af18f2`), `lunay.dll` (LY1A, 73,728 bytes, SHA-256 `46ffcc428b62e49df404345b7357eea3dce32adc0671428bb56c959dd92bce82`), `luna.inf`, `readme.txt`. The readme (Shift-JIS) states that LY1A encodes and decodes YUY2 only, LR1A encodes and decodes 24-bit RGB only, and that the archive may be redistributed unmodified. No source is published and no licence permits taking the code.
- Rung 2 of the sourcing ladder: the two DLLs were analysed statically (Ghidra headless decompilation) to write this specification. No decompiler output, identifiers or code structure were carried into the implementation; it was written from the prose below. The same DLLs, run under Wine 11.23 through a minimal VfW host that calls `DriverProc` directly, were the oracle for everything stated here.
- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Luna_Lossless_Video_Codec) and [Kostya's lossless codec survey](https://codecs.multimedia.cx/2015/03/some-notes-on-lossless-video-codecs/) ("range coder with maybe some simple prediction (left/top)") agree with what was found.

## Stream

- AVI/VfW only. `LR1A`: the compressed BITMAPINFOHEADER is the input header with `biCompression = 'LR1A'` and `biBitCount = 24`. `LY1A`: the same with `biBitCount = 16`. No extra format bytes.
- Every frame is a key frame (`AVIIF_KEYFRAME`); the encoder ignores the previous frame. Frame `n` of a clip codes to exactly the bytes it codes to on its own.
- LR1A accepts BI_RGB 24-bit input with a positive height (bottom-up). LY1A accepts `YUY2` 16-bit input.

## Sample planes

A frame is coded as one sequence of 16-bit symbols made of three planes, one after another. Each plane has a row length (stride) rounded up to a multiple of eight samples:

    stride(w) = ceil(2 * w / 16) * 8

- LR1A: three planes of `width` x `height` samples: red, then green, then blue. Rows are in DIB storage order: the first plane row is the bottom picture row.
- LY1A: a luma plane of `width` x `height`, then a U plane and a V plane of `(width + 1) / 2` x `height`. Rows are top-down as YUY2 is stored. Luma comes from bytes 0 and 2 of each 4-byte YUY2 group, U from byte 1, V from byte 3.

The `stride - width` padding samples at the end of each row are part of the coded sequence, but they carry no picture data. The vendor encoder codes whatever its uninitialised buffer holds there, so its packets for a width that is not a multiple of eight vary from run to run. This implementation writes zero. Decoders ignore them.

## Prediction

Prediction is applied per plane on the `width` real samples of each row, in signed 16-bit arithmetic (results taken modulo 2^16):

1. Horizontal: `h[y][0] = -p[y][0]`, `h[y][x] = p[y][x-1] - p[y][x]` for `x > 0`.
2. Vertical, on `h`: `r[y][x] = -h[0][x]` for `y = 0`, `r[y][x] = h[y-1][x] - h[y][x]` for `y > 0`.

The coded symbol is `r` as an unsigned 16-bit value. Decoding inverts it: `h[0][x] = -r[0][x]`, `h[y][x] = h[y-1][x] - r[y][x]`, then `p[y][0] = -h[y][0]` and `p[y][x] = p[y][x-1] - h[y][x]`. The low eight bits of each reconstructed sample are the output.

## Packet

All integers are little-endian.

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | `N`, the number of distinct symbols in the frame |
| 4 | 12 x N | `N` entries of `symbol` (u32, 0 to 65535), `start` (u32), `count` (u32) in ascending `symbol` order. `start` is the sum of `count` over the smaller symbols. |
| 4 + 12N | rest | range-coded body |

The sum `T` of all counts equals the number of coded samples, padding included: `3 * stride(w) * h` for LR1A, `(stride(w) + 2 * stride((w + 1) / 2)) * h` for LY1A.

## Range coder

A static-model range coder with 32-bit `low` and `range` and byte output.

Encoding: `low = 0`, `range = 0x80000000`. For each symbol: `r = range / T` (integer division), `low += start * r` (modulo 2^32; an overflow is a carry), `range = count * r`, then while `range < 2^24`: output the top byte of `low`, `low <<= 8`, `range <<= 8`. After the last symbol the top byte of `low` is output and `low` shifted four times.

Byte output uses one cached byte plus a run of pending `0xFF` bytes so that a carry can still reach bytes already produced. A byte other than `0xFF` writes the cached byte (none for the very first byte), then the pending `0xFF`s, and becomes the new cached byte. A `0xFF` is added to the pending run. A carry increments the cached byte; if `0xFF`s are pending, the incremented cached byte is written, the pending run is written as zeros except the last, and that last zero becomes the cached byte. At the end the cached byte is written. **Pending `0xFF` bytes still outstanding at the end are not written**; the decoder supplies zeros in their place, which this implementation reproduces in both directions.

Decoding: `code` is the first four body bytes (big-endian), `range = 0x80000000`. For each symbol: `r = range / T`, `v = code / r`, find the entry with `start <= v < start + count`, `code -= start * r`, `range = count * r`, then while `range < 2^24`: `code = (code << 8) | next byte` (zero once the packet is exhausted), `range <<= 8`. Decoding stops after `T` symbols.

## What is refused

- A stream whose width or height is not positive, an LY1A stream with an odd width (YUY2 has no half pair), and a frame whose sample count exceeds 2^26 (refused before allocating).
- A packet shorter than its symbol table; a symbol table whose `N` is zero or above 65536, whose symbols are not strictly ascending or above 65535, whose `start` values are not the running sum of the counts, or whose total `T` is not the frame's sample count; a body value outside the table.

The vendor decoder checks none of these. It also writes `T` symbols into a buffer sized for the frame without a bound, which this implementation does not reproduce.

## Verification

- Encoder output against `lunar.dll`/`lunay.dll` encoding the same synthetic pictures under Wine: byte-identical packets for LR1A 1x1, 16x8, 33x17, 64x64 (flat) and 320x240, and LY1A 2x1, 16x8 and 320x240. These are pictures whose padding the vendor happened to leave at zero, or that have no padding at all. The SHA-256 of each vendor packet is in `LunaVideoCodecTests`. A two-frame clip gave the same two packets as the frames coded alone.
- Widths with padding (LR1A 3x5, 15x7, LY1A 24x6): the vendor packets differ from ours only through the padding samples. Our decoder reconstructs the vendor packets pixel for pixel. The vendor decoder reconstructs our packets of the same pictures pixel for pixel. The vendor's 3x5 packet is committed in the tests.
- No real Luna clip was found, so none was compared.

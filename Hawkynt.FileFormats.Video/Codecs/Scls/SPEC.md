# MSU Screen Capture Lossless Codec (SCLS) — bitstream

This describes the coding of 16-, 24- and 32-bit SCLS video as `SCLS.DLL` 1.2 (121,344 bytes, from
the MPlayer `newcodecpack` driver collection) reads it. It was written first, from static
analysis of that binary (AGENTS.md rung 2: Ghidra headless decompilation, read for behaviour
only; nothing was copied or transliterated) and from black-box runs of the same driver under
Wine. `SclsVideoDecoder` and `SclsVideoEncoder` were then written from this document.
The vendor's release notes and the transport contract are in `../../SCLS.md`.

The coding is a close relative of FFmpeg's ScreenPressor v1 (`scpr.c`, LGPL), which is the same
vendor's successor; the arithmetic coder and the block/run structure match, the model sizes and
the meaning of several symbols differ. Where this file and `scpr.c` disagree, this file follows
the SCLS driver.

## Picture buffer

Every frame is coded on one buffer of `width × height` pixels of three bytes each, rows packed
with no padding, in the order of the bitmap the stream format describes (bottom-up for a positive
`biHeight`). The three bytes are called `c0 c1 c2`; in a 24- or 32-bit Windows bitmap they are
blue, green, red. A 32-bit stream (input `biBitCount` 32) codes exactly the same three bytes; the
driver writes them into the first three bytes of each four and leaves the fourth untouched. A
16-bit stream codes three bit fields of each pixel instead; see "16-bit streams" below, which
lists every difference.

"Up" below means the previous row in buffer order (offset `−3·width`), "left" the previous pixel.
The driver writes its 24-bit result directly into the output buffer with this packed stride, so a
width whose rows are not a multiple of four bytes comes out skewed in a VfW host; the vendor asks
for even widths.

## Range decoder

State: `low`, `range`, `code`, all 32-bit unsigned. Start (at a given byte position `p`):
`code` = the 32-bit big-endian value of bytes `p+1 … p+4` (byte `p` is read and shifted out),
`low = 0`, `range = 0xFFFFFFFF`; reading continues at `p+5`.

Decoding one symbol from a model of `n` symbols with frequencies `f[0..n-1]`, total `T` and
increment `inc`:

```
v = floor((code − low) · T / range)               (unsigned 32-bit difference, 64-bit product)
s = the smallest symbol with f[0] + … + f[s] > v;   c = f[0] + … + f[s−1]
a = floor(c · range / T)
low   += a + 1
range  = floor((c + f[s]) · range / T) − (a + 1)
while range < 2^24:  code = code << 8 | next byte;  low <<= 8;  range <<= 8
f[s] += inc
if T + inc ≤ 0x10000:  T += inc
else:                  every f[i] = (f[i] >> 1) + 1, and T = the sum of the new f[i]
```

The encoder is the matching carry-propagating coder: `low` is kept to 33 bits, the same
interval `[low + a + 1, low + floor((c + f[s])·range/T))` is chosen, and the top byte of `low`
is shifted out (with a pending-byte/carry count) whenever `range < 2^24`. It begins with one
byte that the decoder discards and ends by flushing five bytes.

## Models

Every model starts with all frequencies 1 and the total equal to the symbol count.

| name | count | symbols | increment |
|---|---|---|---|
| `C0[4096]`, `C1[4096]`, `C2[4096]` | 3 × 4096 | 256 | 400 |
| `RUN[2048]` | 2048 | 256 | 400 |
| `FILL` | 1 | 4 | `P3` |
| `BLOCKTYPE` | 1 | 5 | `P0` |
| `BLOCKRUN` | 1 | 256 | 20 |
| `BOUND` | 1 | 256 | 1 |
| `SX1`, `SY1`, `SX2`, `SY2` | 4 | 16 | `P1` |
| `MVX`, `MVY` | 2 | 16 | `P2` |

`P0 … P3` are increments the stream can change: they start at 10, 100, 100, 1000 when the
decoder is created; a key frame whose first byte is 0 sets them to 1, 10, 10, 1 (and they
stay so). Every model is reset on a key frame; inter frames continue with the models as the
previous frame left them.

### Colours and runs

A colour context `(cx, cx1)` starts at (0, 0) where stated. One colour is decoded as

```
c0 = decode(C0[cx + cx1]);  cx1 = (cx & 63) << 6;  cx = c0 >> 2
c1 = decode(C1[cx + cx1]);  cx1 = (cx & 63) << 6;  cx = c1 >> 2
c2 = decode(C2[cx + cx1]);  cx1 = (cx & 63) << 6;  cx = c2 >> 2
```

A colour that is copied instead of decoded sets `cx1 = (c1 >> 2) << 6` and `cx = c2 >> 2`,
which is what decoding it would have left. A run length is decoded from
`RUN[(c2 >> 2) + ((c1 >> 3) << 6)]`, that is `RUN[cx + ((cx1 >> 1) & 0x7C0)]`. A run of `n`
writes the colour to the next `n` positions; a run of 0 writes nothing and the next colour is
decoded for the same position.

## Packets

Whether a packet is a key frame is not in the packet: the driver takes it from the
container's key-frame flag (`ICDECOMPRESS_NOTKEYFRAME`). The first byte then means:

| frame | byte 0 | meaning |
|---|---|---|
| key | 1 | stored: `width·height·3` raw bytes follow; all models are reset |
| key | 0 | set `P0..P3` to 1, 10, 10, 1, then an intra frame from byte 1 |
| key | other (2 is written) | intra frame from byte 1 |
| inter | 0 | unchanged: the previous frame again |
| inter | bit 1 set | colour substitution; then, if bit 0 is set, block coding continues in the same range coder, else the substituted previous frame is the frame |
| inter | bit 1 clear, not 0 | block coding, range coder starting at byte 1 (1 is written) |

An empty packet carries no frame.

### Intra frame

All models reset, `(cx, cx1) = (0, 0)`, range coder started at the given byte. Walk the buffer
position `k` (in pixels) from 0 to the end:

```
if k ≤ width:  t = 0  else  t = decode(FILL)
t = 0: decode a colour
t = 1: the colour at k − width − 1 (up-left)
t = 2: the colour at k − width     (up)
t = 3: the colour at k − width + 1 (up-right)
decode a run n, write the colour n times from k
```

### Colour substitution (inter, bit 1)

Bytes 1–3 are a 24-bit big-endian count `N`; the range coder starts at byte 4. `N` pairs follow,
each two colours decoded with the context reset to (0, 0) before each colour: the first is the
colour to replace, the second its replacement (a later pair for the same colour wins). Every
pixel of the previous frame whose `c0 c1 c2` equals a replaced colour is changed to its
replacement, before anything else uses the previous frame.

### Block coding (inter, bit 0)

The picture is cut into 16×16 blocks, `bw = ceil(width/16)` by `bh = ceil(height/16)`, numbered
in buffer order; edge blocks are clipped to the picture.

1. Four symbols from `BOUND`: `first = b0 + 256·b1`, `last = b2 + 256·b3`.
2. All block types are 0. For `i` from `first` while `i ≤ last`: `v = decode(BLOCKTYPE)`,
   `n = decode(BLOCKRUN)`, and the next `n` blocks from `i` get type `v`.
3. `(cx, cx1) = (0, 0)`. For every block in order, with its rectangle `[x0, x1) × [y0, y1)`:
   * type 0: copy the block from the previous frame;
   * otherwise let `t = type − 1`;
     * if `t & 1`: copy the whole block from the previous frame, then decode
       `x0 += SX1`, `y0 += SY1`, `x1 = x0_old + SX2 + 1`, `y1 = y0_old + SY2 + 1` — a sub-rectangle;
     * if `t & 2`: `mvx = decode(MVX) − 8`, `mvy = decode(MVY) − 8`, and the rectangle is copied
       from the previous frame displaced by `(mvx, mvy)`;
     * else the rectangle is run-coded: starting at `(x0, y0)`, for each position
       `t' = 0` if `x < 1` or `y < 1`, else `t' = decode(FILL)`;
       `t' = 0` decodes a colour, `1` takes up-left, `2` up (both from the frame being
       built), `3` the previous frame's colour at the same position; then a run `n` writes the
       colour `n` times, advancing `x` and wrapping to `x0` of the next row at `x1`.
       Runs are not stopped at `y1`.
4. The frame becomes the previous frame.

## 16-bit streams

A stream whose format has `biBitCount` 16 is coded by a second class in the driver that differs
from the above only in the points listed here.

* **Stream format.** 52 bytes: the `BITMAPINFOHEADER` (`biSize` 52, `biCompression` `SCLS`) and
  three 32-bit masks `m0 m1 m2` at offset 40. The vendor's encoder writes 0x7C00, 0x03E0,
  0x001F for a `BI_RGB` source (5-5-5) and copies the source's masks for `BI_BITFIELDS`. The
  decoder reads the masks from offset 40 whatever `biCompression` says, and only hands out
  16-bit pictures with the same masks.
* **Pixels.** Each pixel is a little-endian 16-bit word `v`, rows packed with no padding. The
  coder works on `c0 = (v & m0) >> s0`, `c1 = (v & m1) >> s1`, `c2 = (v & m2) >> s2`, where `si`
  is the position of the lowest set bit of `mi`; so with the usual masks `c0` is red, `c1`
  green and `c2` blue, the reverse of the 24-bit order. A picture is written back as
  `(c0 << s0) + (c1 << s1) + (c2 << s2)`, so bits outside the masks (bit 15 of a 5-5-5 word)
  come out 0. The models stay at 256 symbols.
* **Context.** Components are not shifted: after a coded component `cx1 = (cx & 63) << 6` and
  `cx = c` (not `c >> 2`); a copied colour sets `cx1 = (c1 & 63) << 6` and `cx = c2`. The run
  model is chosen with the same expression, `RUN[cx + ((cx1 >> 1) & 0x7C0)]`.
* **Stored key frame** (first byte 1): `width·height·2` bytes of pixel words.
* **Inter frames.** A first byte of 0 repeats the previous frame; any other first byte means
  block coding with the range coder starting at byte 1. There is no colour substitution.

Everything else — the range coder, the models and their increments, `P0..P3` and the key-frame
byte 0, intra prediction, the block types, sub-rectangles, motion and run coding — is as for
24 bits.

## What is refused

The driver checks none of the following; this decoder refuses each by name rather than
reading or writing outside the picture: a run past the end of the picture, a block-type run
past the last block, a sub-rectangle or motion vector reaching outside the picture, a stored frame shorter than the picture,
a range coder running past the end of the packet by more than its four-byte look-ahead, an
inter frame with no previous frame, and pictures larger than 16384 × 16384. Odd widths are
decoded (the vendor's encoder refuses them). For 16-bit streams also: a mask that is 0, or one
whose field is wider than eight bits (its values would not fit the 256-symbol models).

## Verification

`somewins.avi` (the published sample, MD5 `7b59d2e0844b612b3a8e98a1bf802865`, 640×480,
214 packets) was decoded by the vendor driver under Wine through a VfW host. The MD5 of every
output frame was recorded; `SclsVideoCodecTests` compares this decoder's frames with those
digests when `SCLS_SAMPLES` names the sample's directory. Synthetic streams written by
`SclsVideoEncoder` were decoded by the vendor driver the same way and the digests of its output
are committed in the tests, so the writer is checked against the vendor in CI without the
binary.

16-bit streams were checked the same way, with the vendor's own encoder as the source of
streams that use every mode it writes: synthetic 5-5-5 clips (see `SclsVideoCodecTests`) were
encoded and decoded by the vendor driver under Wine, and this decoder reproduces the driver's
output words for every frame (the digests are committed; the vendor's encoded streams are not).
The driver also decodes `SclsVideoEncoder`'s 16-bit output to its source pictures.

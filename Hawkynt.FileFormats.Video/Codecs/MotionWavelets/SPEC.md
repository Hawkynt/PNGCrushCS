# Aware Motion Wavelets (MWV1)

Issue [#1427](https://github.com/Hawkynt/PNGCrushCS/issues/1427). A recovered specification of the
bitstream and of the picture the vendor's Video for Windows driver (`icmw_32.dll`) shows for it.
All names are ours. Multi-byte fields are big-endian unless stated otherwise.

## Sources and rung

- **Rung 2, reference reading:** [NihAV's decoder, snapshot fd9b8b44f7fff6b492b682850e291f82ba77968c](https://github.com/Pheo/nihav/blob/main/nihav-misc/src/codecs/mwv1.rs)
  (AGPL-3.0), [MultimediaWiki: Motion Wavelets](https://wiki.multimedia.cx/index.php/Motion_Wavelets) and
  [Kostya's notes](https://codecs.multimedia.cx/2021/12/looking-at-aware-motionwavelets/). They gave the
  tag layout, the band order and the symbol meanings. No code was taken.
- **Rung 2, the vendor driver:** `icmw_32.dll` from the [sample corpus](https://samples.ffmpeg.org/V-codecs/MWV1/),
  studied by static analysis into a written specification and run under Wine in a small ICDecompress /
  ICCompress host as a black-box oracle. Everything about reconstruction below (fixed-point
  dequantisation, lifting, colour conversion, fields, D7) comes from that work. Where the driver and
  NihAV disagree the driver wins: NihAV reconstructs in floating point to YUV, the driver in 16-bit
  integers to BGR24, and NihAV's alternate codebook has 16:FFFF for symbol 0 where the driver has 16:FFE4.
- **Constants** (the two codebooks, run and escape tables) are copied exactly; they were compared entry
  by entry with the tables in the driver.

The driver has a second, floating-point reconstruction path that it only takes on CPUs without MMX.
It is not what any user of the last 25 years has seen and is not specified here.

## Configuration

The stream format is a 40-byte BITMAPINFOHEADER (`biSize` 104, `biCompression` MWV1) followed by a
64-byte block:

| offset | field |
|-------:|-------|
| 0 | u32 block size, 64 |
| 4 | u32 marker, 7 |
| 8 | u32 version 1-6 (the vendor encoder writes 6; the driver refuses anything above 6) |
| 12, 16 | u32 width, height (these, not the bitmap header, are used) |
| 20-47 | source format, informative |
| 48 | u32 flags |
| 52, 54 | u16 vertical and horizontal luma transform depth |
| 56-63 | chroma depths, written as luma - 1 and ignored by the driver |

Flags: 0x100 grayscale (no chroma bands, chroma is 128); 0x2 interlaced, with 0x4 one field per packet
(0x10 additionally fills the other lines by interpolation), or with 0x40 (version 4 and later) both
fields per packet. Other bits are ignored.

## Packets

A packet is a chain of chunks, each `FF FF FF FF tag`. An empty packet is a dropped frame: the driver
writes nothing and the previous picture stays.

- `AA` header: u32 length counting itself, u16 low-band offset per plane (Y, then Cb and Cr unless
  grayscale), u8 field byte (version 2 and later), u32 packet length (version 5 and later). Reading
  stops at that packet length. The rest up to the stated length is skipped.
- Chunks before the first band: `D7` rectangle (u32 length >= 13, u16 x, y, w, h, u8 n), `DD` text
  overlay, any other tag: u32 length counting itself, skipped.
- Bands: `D1`, u8 mode, and for modes other than 0 a u32 quantiser q, then MSB-first entropy data
  padded to a byte. Mode 0 is a band of zeros.
- In two-field streams a second picture follows the first, with an `AB` header (as `AA` without the
  packet length).

## Geometry

Luma is `W x H'` and chroma `W/2 x H'/2`, where `H'` is the coded height: `H`, or `ceil(H/2)` for one
field, or `H/2` for two. With `L` luma levels, chroma has `L - 1`. Level sizes halve rounding up; each
level splits into a low part (the first `ceil(n/2)` samples in each direction) and the rest. Band order:
the three low bands (Y, Cb, Cr), then for each detail level from the coarsest the HL, LH and HH bands,
each of Y, Cb, Cr where that plane has the level. A band is scanned in rows, even rows left to right,
odd rows right to left; runs follow the same path.

## Entropy coding

Two prefix books of 256 symbols. Ordinary book (modes 1, 5, 9): symbols 5-127 and 129-251 are the
values -123..-1 and 1..123; 252-255 are runs of 1-4 zeros; 2, 3, 4 are runs of 5, 21, 277 plus a 4-,
8- or 12-bit number; 0, 1, 128 are escapes of 8, 12, 16 bits with bases 124, 252, 2300. Alternate book
(modes 2, 10): 0-64 are the values -32..32 (0 has no code), 65-123 runs of 1-59, 239-250 runs with
12 widths and bases, 255 and 254 escapes of 10 and 14 bits with bases 33 and 545. An escape reads k
bits x, `x -= 2^(k-1)`, and gives `x + base` for x >= 0, else `x - base + 1`. A run past the band end is
an error.

## Dequantisation

The step is `f = float32(float32(q / 32768) * g)` with gain `g = 2^r` for detail level r (r = 0 the
coarsest) and 1 for low bands. From the bit pattern of f: mantissa `m = 0x4000 | (bits >> 9 & 0x3FFF)`,
shift `s = 141 - exponent`, half `h = 2^(s-1)`, bias `b = (m + 1) >> 1` for modes 9 and 10, else 0.
All results are stored as 16-bit integers.

- Modes 1 and 9, value v: `sign(v) * ((|v| m + h + b) >> s)`.
- Modes 2 and 10, value v: `sign(v) * trunc((|v| + 0.5 if mode 10) * f + 0.5)` in double precision.
- Escapes, all modes but 5: `(int16(v) m + h ± b) >> s`, the bias taking the sign of v.
- Mode 5 (low bands): a 32-bit accumulator adds each value; the coefficient is the accumulator times f
  rounded half away from zero. A run repeats the last coefficient.

Then each plane's low band gets `(offset - 128) << levels` added with saturation.

## Synthesis

16-bit saturating integer lifting, per level from the coarsest: every row horizontally, then every
column vertically. With low part `L`, high part `H` (0 beyond its end), `prev = L[k-1]` (`L[0]` at the
start) and `next = L[k+1]` (at the end `L[k]`, except horizontally for odd lengths of 3, 5 or 7 modulo 8,
where it is `L[k-1]`):

```
c = sat(prev - next);  t = sat(wrap(8 H[k]) + c)
x[2k] = sat(sat(wrap(8 L[k]) + t) + R) >> S;  x[2k+1] = sat(sat(wrap(8 L[k]) - t) + R) >> S
```

`R = 4, S = 3`, except on the last vertical step: `S = n + 3`, `R = 2^(n+2) + 128 * 2^S` (n = levels),
which also restores mid-grey. Vertically, an odd last line is `sat(wrap(8 L) + R) >> S`. A plane with
no levels is its low band as it stands.

## Picture

- **D7:** outside the rectangle (y and h halved for interlaced streams; `top = H' - h - y`,
  x and w rounded down to multiples of 4), luma becomes `wrap(Y << (n - 1))`, in pairs of rows and
  groups of 4 columns. n <= 1 changes nothing.
- **Colour:** with Cb, Cr of the 2x2 block, `a = Cb - 128`, `b = Cr - 128`, `y = wrap(sat(Y - 16) * 74)`:
  `B = clip(wrap(y + wrap(129 a)) >> 6)`, `G = clip(wrap(y - sat(25 a + 52 b)) >> 6)`,
  `R = clip(wrap(y + wrap(102 b)) >> 6)`.
- **Fields:** one field goes to output lines 1, 3, 5, ... (from the top); the other lines keep what was
  there. With 0x10 the driver fills them by interpolation; we write the top line as a copy of the first
  field line and the others as `(above >> 1) + (below >> 1)` per byte, which matches the driver in about
  three bytes of four and is one less in the rest. Two fields go to the even and the odd lines.

## Limits of the driver

- Its colour converter handles 8 pixels and 2 lines at a time and writes past the row otherwise; widths
  that are not multiples of 8 and odd coded heights give scrambled pictures. Refused.
- Its column synthesis runs away on a level 8 or fewer samples wide, and it faults while clearing bands
  narrower than 6 coefficients. Refused.

## Refused by name

Versions 1 and 2 (another band header and D2 chunks; no stream exists to check them), asymmetric
transform depths (their extra one-dimensional levels are unverified), depths of 0 or above 4 (the
encoder never writes them and the gain rule there is unverified), configuration markers other than 7,
the geometry above, D7 rectangles reaching outside the picture, and quantisers that leave no shift for
the fixed-point step (0, or steps of 2^13 and more). A packet that ends before its last band is refused;
the driver keeps its previous picture then.

## Not reproduced

- DD text overlays are skipped; the driver draws the text with built-in bitmap fonts.
- The flag 0x10 interpolation is an approximation (see Picture).
- The driver can decode at half size (one level less); this decoder always decodes the full picture.

## Encoding

`MotionWaveletsVideoEncoder` writes what the vendor encoder writes for a progressive colour source:
configuration version 6, an AA header with offsets 128, field byte 0 and the packet length, low bands
in mode 5, detail bands in mode 9 or 10 (whichever is shorter) or 0 when empty. Its level count is the
vendor's: with the longer side `big`, the shorter `small` and a threshold of 10 when the width is the
shorter side (else 7), halve both (rounding up) while `big & ~1 > 39` and `small >> 1` reaches the
threshold, at most 4 times. Sizes are the vendor encoder's: widths that are multiples of 16 from 80 to
2048, heights that are multiples of 4 from 60 to 2048. The vendor encoder controls a bit rate; ours uses
one quantisation step for every band (q chosen so `f = step * 2^levels` everywhere) and the analysis is
the exact inverse of the lifting above, in double precision.

## Verification

- The decoder's pictures equal the driver's byte for byte on every picture of `test.avi` (15) and
  `crash-wavelets.avi` (403, of which 20 empty and one cut short); the SHA-256 digests are in
  `MotionWaveletsRealSampleOracleTests`. The written specification behind it was also checked against
  streams made by the vendor encoder (bit rates 0.3 to 4.9 bits per pixel, every input format it takes,
  grayscale, one and two fields, sizes from 80x60 to 2048x64 and 96x2048).
- Packets from `MotionWaveletsVideoEncoder` (two pictures each at 80x60, 176x144, 320x240 with steps
  0.25, 2 and 16, 640x480, 2048x64, 96x2048 and 80x2048) were decoded by the driver under Wine; its
  pictures equal this decoder's byte for byte. The 80x60 one is committed with the driver's digest.
- Not verified: the flag 0x10 interpolation (approximated), DD overlays, half-size decoding, versions 1
  and 2, asymmetric depths.

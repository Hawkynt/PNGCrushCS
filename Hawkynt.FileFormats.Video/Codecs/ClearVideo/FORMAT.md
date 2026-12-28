# Iterated Systems ClearVideo packet specification

The verified authoring profile uses the AVI `UCOD` tag, even display
dimensions, 4:2:0 samples, DCT intra packets, and predictive packets
with reference-copy flags or quadtrees. The broader ClearVideo family
also includes RealMedia, QuickTime and several predictive block dialects.
[ClearVideo format notes](https://wiki.multimedia.cx/index.php/UCOD).

## Stream setup and framing

Write `UCOD` in the AVI stream handler and in the little-endian
BITMAPINFOHEADER compression field. The independent AVI decoder accepted
a 40-byte bitmap header with a default predictive tile size of 16, and
a 150-byte extended header with a little-endian tile size at offset
134. The 150-byte vector uses `biSize = 150`. Tile sizes 16 and 32 are
covered by the writer vectors. Align AVI chunks to even lengths
independently of entropy bit padding. Each nonempty packet represents
zero or one displayed picture.

| First byte | Packet |
| --- | --- |
| `02` | DCT intra picture; mark the AVI packet as a keyframe |
| `00` | Predictive picture; requires a previous decoded picture |
| `30` | No picture; keep the prior reference |

The FFmpeg-compatible decoder selects intra when bit 1 is set, and no
picture when the low seven bits are `0x30`. A `CLV1` QuickTime
packet has a prefix of `1 + 8*(first_byte + 1)` bytes before this
type byte. Preserve that prefix when remuxing an existing packet.
Fresh QuickTime prefix semantics remain outside the verified profile.

## Intra picture

The first six bytes are the picture type, four header bytes and an
unsigned AC quantizer at offset 5. The authored vectors put the
big-endian total packet length at offsets 1 through 4. Entropy starts
at offset 6 and is read most significant bit first. Complete the last
byte with zero bits.

The coded raster uses 16 × 16 macroblocks in top-to-bottom,
left-to-right order, rounding both display dimensions up to the
macroblock size. Each macroblock begins with six AC-presence bits,
high bit first. The six blocks are the four luma quadrants in row
order, Cb, then Cr. Each block has eight rows of eight samples.
Crop reconstruction to the display dimensions.

Every block begins with a signed DC difference from the DC VLC book.
Use the `Dc` and `Ac` constants in [ClearVideoTables.cs](ClearVideoTables.cs).
Each key encodes its bit width using a leading sentinel one. Omit
that sentinel when writing the code. The key `0x3`, for example,
represents the one-bit code `1`. Copy the complete codebooks,
including their code widths. They are also available in the
[FFmpeg ClearVideo tables](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/clearvideodata.h).

Start the three plane-above DC states and four left DC states at 32.
For blocks 0 to 3, use plane 0 and left state `block / 2` rounded
down. For blocks 4 and 5, use plane `block - 3` and left state
`block - 2`. Predict from the above state in the first
macroblock column when the block is the first luma block in its
row or either chroma block. Otherwise predict from the left state.
Add the signed difference. Update the left state every block and
the above state when selected. The inverse transform takes the
resulting DC count multiplied by 32. For a DC-only block, all
64 output samples are the DC count multiplied by four, clamped
to the range 0..255.

When the AC-presence bit is clear, the other coefficients are zero
and no AC codes follow. When set, start at AC zigzag index 1 and
emit one or more run, magnitude and last symbols. A normal symbol
has magnitude in bits 0–3, zero run in bits 4–11, and last flag
in bit 12. Append the sign as one bit, with one for negative.
To escape, emit symbol `0x1bff`, then one last flag, six run bits,
and a signed two's-complement eight-bit value. Before storing a
coefficient, advance by the run, then advance by one after it.
Require a last flag before exceeding index 63. Unspecified
coefficients remain zero.

For quantizer `q` and nonzero signed level `v`, the reconstructed
coefficient has magnitude `q*(2*abs(v)+1) - (1 - (q & 1))` and
the sign of `v`. The two-pass inverse DCT, including the integer
rounding and 16-bit intermediate values, is defined by the
existing [ClearVideo decoder](../ClearVideoDecoder.cs). A writer can
choose representable signed levels by minimizing reconstruction
error. To check a writer's reconstruction, compare the decoded
planes to this integer transform.

## Predictive pictures

With packet type `00`, entropy starts at offset 1. Visit every
tile in raster order and emit one bit set to one to reuse the
predicted motion without further syntax. The tile grid is the
display width and height rounded up to the selected tile size.
If every tile has this flag after an intra picture, the motion
prediction stays zero, and this packet reproduces all three
planes of the prior reference. Pad the entropy to a byte with
zero bits.

### Motion prediction

Retain the returned luma vector for every tile in the current picture.
On the top row, predict zero on the leftmost tile and use the tile
immediately to the left elsewhere. On later rows, use the tile
immediately above at the first and last column. For other columns,
take the componentwise median of the left, above and upper-right
vectors. Clamp the predicted vector to the displacement range in
which a full tile stays inside the padded tile grid.

With the predictive bit set, use the predicted vector for luma,
and halve each component toward zero for both chroma planes.
With the bit clear, read one quadtree per plane, in Y, Cb, Cr
order. Start Y with the predicted vector. Start both chroma
trees with the returned luma root vector halved toward zero.
An explicit luma root returns its vector for the tile's future
neighbors even when one or more children subdivide.

### Quadtree syntax

For each node read flags, motion and bias in that order. The
following table gives the VLC book suffix from
[ClearVideoTables.cs](ClearVideoTables.cs). An absent book means
the corresponding field is zero and consumes no bits.

| Plane and depth | Flags book | Motion book | Bias book |
| --- | ---: | ---: | ---: |
| Y, 0 | 0 | 0 | |
| Y, 1 | 1 | 1 | 1 |
| Y, 2 | 2 | 2 | 2 |
| Y, 3 | | 3 | 3 |
| Cb, 0 | 4 | | |
| Cb, 1 | 5 | 5 | 5 |
| Cb, 2 | | 6 | 6 |
| Cr, 0 | 7 | | |
| Cr, 1 | 8 | 8 | 8 |
| Cr, 2 | | 9 | 9 |

Motion symbols carry signed X in the low byte and signed Y in
the high byte. Symbol `0x13` instead introduces signed eight-bit
X and Y values in that order. Add the resulting delta to the
plane's initial motion vector to get this node's vector. A bias
symbol is a signed 16-bit value. Symbol `0x0001` instead introduces
a signed 16-bit value in the stream.

If flags are zero, copy a square of the previous picture at the
displacement, add the bias and clamp samples to 0..255. With
nonzero flags, visit four half-sized children in the order top
left, bottom left, top right, bottom right (flag bits 0–3).
A clear bit copies that child with the current node's motion
and bias. A set bit introduces the next level of syntax, using
the plane's original initial motion vector as its prediction.
Refuse subdivision below a one-sample square or a copy beyond
the padded grid. Set the area outside the visible picture to
neutral 128 in the retained reference.

These are the quadtree rules in the existing FFmpeg-compatible
decoder. The original implementation also contains predictive
dialects with other block version flags, tile modes and codebooks.
Authoring those dialects and reproducing native rate control
require separate verification.
[ClearVideo format notes](https://wiki.multimedia.cx/index.php/UCOD).

## Independent writer vectors

The 16 × 16 packet pair below produces the same picture twice.
The luma quadrants are 192, 132, 96 and 64. The chroma planes
are constant 160 and 112, respectively.

```text
Intra: 02 00 00 00 0e 01 00 04 81 20 0a 10 12 30
Copy:  00 80
```

For larger vectors, repeat the same six DC counts `48 33 24 16 40 28`
in each macroblock, calculating deltas from the continuous predictors.
Use AC quantizer 1, all six AC flags clear, and one all-copy
predictive picture after the intra. FFmpeg 9.1 decoded every output
sample to the expected concatenated Y, Cb and Cr planes in both
pictures. Run `ffmpeg -v error -i input.avi -an -pix_fmt yuv420p -f rawvideo output.yuv`.

| Geometry | AVI bitmap header | Predictive tile | Two-picture output SHA-256 |
| --- | ---: | ---: | --- |
| 16 × 16 | 40 | 16 | `45fb0b8c6a38f2858b86f5bf3592670fdb4d5b91882559ba75498f7ba198bbb3` |
| 18 × 20 | 40 | 16 | `ad9b5cf8302fe871edd2152479059dd412b7489fab3f5632115b03d7982c1043` |
| 32 × 32 | 150 | 32 | `04f21bb4c7d42a844b4610eca01b10611bb72e4289b22c05792b3d7aa2c3c0f6` |
| 48 × 32 | 150 | 16 | `5cac8237ab9ecbd0df8a19646979b7d73bb949c7f341a4a5aeba90cc83fe44f8` |

Two single-picture 16 × 16 vectors exercise the AC coding. Only
the top-left luma block has nonconstant samples. Each of its eight
rows equals the row shown. All other samples are 128.

| AC mode | Intra packet | First eight decoded luma samples |
| --- | --- | --- |
| Normal, level +1, quantizer 16 | `02 00 00 00 09 10 82 ef 80` | 136, 135, 133, 130, 126, 123, 121, 120 |
| Escape, level −7, quantizer 9 | `02 00 00 00 0b 09 82 0e 07 cf c0` | 105, 108, 115, 123, 133, 141, 148, 151 |

Two predictive vectors exercise the full tree. Both use a tile
size of 16. FFmpeg 9.1 matched the independently constructed
expected planes for every sample.

- Use the neutral 16 × 16 intra `02 00 00 00 08 01 03 f0` and
  follow it with
  `00 4a 8c 07 ff 80 00 5b c4 3f fa 00 07 ad 43 ff e7 ff b8`.
  The top-left 2 × 2 samples of Y, Cb and Cr become 133, 135 and
  119. All other samples remain 128. The combined decoded pictures
  have SHA-256 `949f3dcbb59f07e3c287b3f5b8f6ce55fb39ba6e6f9a834ff2a6764768fd563a`.
- Use the 32 × 32 intra with quadrant levels from the table above
  and follow it with `00 2b 80 40 4e`. The top-left tile codes
  an escaped motion vector of (1, 1). The three all-copy tiles
  predict (0, 1), (1, 0) and (0, 0) in raster order after clamping.
  Chroma remains unchanged. The combined decoded pictures have
  SHA-256 `64907be8212ec9a32d64356d1bafc823ce6881d8f32e9b4a76d62319443af33a`.

Given a supported header and an intra followed by an all-copy packet,
when decoded, then both visible pictures have the expected planar
samples. Given a crop smaller than the padded grid, when written,
then every coded macroblock and predictive tile is present, and
the decoded picture keeps its exact visible dimensions.

## Native encoder evidence

The archived x86 `clrvidcc.dll` has SHA-256
`54caa524732fa4691199758b9b31b50c28cc2025efbc9c20138f38ba78aadd5b`.
It exports the cdecl functions `WinDLLSHIMOpen` (RVA `0x1c20`),
`WinDLLSHIMClose` (`0x1c40`), `WinDLLSHIMChunk` (`0x1c60`) and
`WinDLLSHIMQuery` (`0x1c80`). Headless Ghidra traces Open to the
format and encoder configuration at `0x10023950`, and Chunk to
the frame dispatcher at `0x10024340`. That dispatcher selects
the predictive writer at `0x10024840` or the intra writer at
`0x10024cd0` via `0x100246d0`. Use the artifact identified by
its digest when reproducing these addresses.
[Encoder and decoder cores](https://samples.ffmpeg.org/drivers32/UCOD-ClearVideo/ucod2/).

The separate AVI decoder wrapper `clrviddd.dll` in the vendor ZIP
contains named PE resources of type `TABLE`, including `DCT`,
`HUFF`, `CVLHUFF` and `VQ`. The archived encoder DLL exports
the core shim rather than the Video for Windows `DriverProc` entry
point. It expects host format records and encoder state. The original
VfW encoder wrapper and a successful native authoring run remain
unverified. [Vendor decoder wrapper](https://samples.ffmpeg.org/V-codecs/UCOD/official_UCOD/).

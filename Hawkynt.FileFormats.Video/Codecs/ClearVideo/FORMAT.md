# Iterated Systems ClearVideo packet specification

The verified authoring profile uses the AVI `UCOD` tag, a 150-byte
version-5 format record, even display dimensions, 4:2:0 samples, DCT
intra packets, and predictive packets with reference-copy flags or
quadtrees. The broader ClearVideo family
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
| `22` | DCT intra picture. Mark the AVI packet as a keyframe. |
| `02` | Alternate intra flag used by the FFmpeg-only vectors |
| `00` | Predictive picture; requires a previous decoded picture |
| `30` | No picture; keep the prior reference |

Use `22` for native version-5 writing. The FFmpeg-compatible decoder
selects intra when bit 1 is set, and no picture when the low seven bits
are `0x30`. When a packet is delivered to the decoder with the `CLV1`
tag, a prefix of `1 + 8*(first_byte + 1)` bytes precedes the type byte.
Preserve that prefix when remuxing an existing packet. The verified
QuickTime profile uses `UCOD` and starts directly with the type byte.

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
VfW evaluation distribution registered `CLRVIDCD.DLL` for `VIDC.UCOD`.
That wrapper and a successful native authoring run remain unverified.
[Vendor decoder wrapper](https://samples.ffmpeg.org/V-codecs/UCOD/official_UCOD/),
[contemporary description of the encoder](https://jmcgowan.com/avicodecs.html).

## Native AVI format record

The two archived eMajix ClearVideo 1.5 sample headers declare
150-byte `strf` records with `biSize = 150` and compression `UCOD`.
The AVI stream handler in these samples is lowercase `ucod`.
The final eight words are little-endian 32-bit values.

| Byte offset in `strf` | 512 × 272 sample | 704 × 384 sample | Decoder use |
| ---: | ---: | ---: | --- |
| 118 | 512 | 704 | Coded width |
| 122 | 272 | 384 | Coded height |
| 126 | 0 | 0 | Unresolved |
| 130 | 1 | 1 | Copied into the core configuration |
| 134 | 32 | 32 | Predictive tile side |
| 138 | 0 | 0 | Unresolved |
| 142 | 5 | 5 | Selects the predictive codebook layout |
| 146 | 5 | 5 | Values 0 through 6 and `0x99` pass the wrapper's version check |

Both samples have identical bytes 40 through 117. Preserve that
extension when remuxing an original recording. The two 150-byte
records can be reproduced by reading only bytes 172 through 321
from the archived sample files. The archive's 320 × 240 and
576 × 320 clips use the same six configuration words at offsets
126 through 149. The archived 160 × 120 ClearVideo 1.1 recording
uses the final eight words `160, 120, 0, 1, 16, 0, 5, 4`, so the
codebook selector and version check are separate fields.
[ClearVideo 1.5 sample headers](https://samples.ffmpeg.org/V-codecs/UCOD/official_UCOD/).
[ClearVideo 1.1 sample header](https://samples.ffmpeg.org/V-codecs/UCOD/).

In `clrviddd.dll`, the format setup at `0x100027a0` also recognizes
the legacy case where the 32-bit word at offset 28 of the bitmap
header is 6. It supplies coded dimensions from the base header
and a default 16-pixel tile. It uses the two base-header words
at offsets 24 and 28 as the codebook selector and version check,
respectively. The native wrapper initialization at `0x100030b0`
maps the selector to the following settings.

| Raw selector | Core packing value | Normalized selector | Predictive resource |
| ---: | ---: | ---: | --- |
| 0–2 | 0 | 2 | `HUFF` |
| 3 | 1 | 0 | `HUFF` |
| 4 | 1 | 1 | None loaded |
| 5 | 1 | 2 | `HUFF` |
| 6 | 3 | 6 | `CVLHUFF` |

The wrapper loads `DCT` and `VQ` independently of that selection.

## Native version-5 writer vectors

For fresh files, set `biSize` to 150, the plane count to 1, bit count
to 24, compression to `UCOD` and `biSizeImage` to width × height × 3.
Zero the remainder of the base format record except the display
dimensions. Zero bytes 40 through 117. Write the coded dimensions
at offsets 118 and 122, using the same values as the display
dimensions in this profile. Set the word at offset 130 to 1, offset
134 to 16 or 32, and offsets 142 and 146 to 5. Zero offsets 126 and 138.

Rebuild the eight writer vectors above using this record and replace
their initial `02` bytes with `22`. Leave the predictive packets and
the remainder of the intra packets unchanged. FFmpeg 9.1 produces
the same planar bytes as in the original vectors. The Windows
decoder returns the expected pixels in all eight cases. Its 24-bit
output is bottom-up BGR. For the 18 × 20 case, hash the first 1,080
visible bytes of each 1,200-byte output buffer. For the other cases,
hash the entire output buffer for each picture.

| Vector | Native visible output SHA-256 |
| --- | --- |
| 16 × 16 DC and copy, tile 16 | `ef5e1df3628a44f775cb9923142d841cedd07e7ebdf79541f3a8bb3a291c409a` |
| 18 × 20 DC and copy, tile 16 | `d94306963f6da0786f07aa1f081dab214f695914e2fcdda67623da5001df6625` |
| 32 × 32 DC and copy, tile 32 | `7ec9c0963763389de6c666bd25fe1ad9b3066284a9ec90ce8303fababf83e951` |
| 48 × 32 DC and copy, tile 16 | `51ae12bf370fac4c4cf16d3a67312eac5356383f756381aaa7181344db0c394c` |
| 16 × 16 normal AC | `f8ededbe3ad7635f3ac1beb78a6adbc1f6b384d346828f78387aff5c5fe1b3b8` |
| 16 × 16 escaped AC | `e122e904f7e426bdb61190056507d03ff8bcd0192307ee4990c14a1417cb6550` |
| 16 × 16 predictive bias | `53afe0d6e6ff77657cc04db7e044bafdee1a4cb342ec796e97a58d8d1dcab14b` |
| 32 × 32 predictive motion | `add061cce83553784c0fb0f4f2a822d7e556217d0a24c6875ca2791fc98886d1` |

Use the two DLLs in `ClearVideoDecoder.zip` as the native oracle.
The wrapper SHA-256 is
`75783252a0ccf5121a9dd7849ec826d5c4d77ca241e05e064c3eec662f6709a1`
and the core SHA-256 is
`4a48b9a4d91118ed6e31dc75fe681c7a13c43250c62a27d004dd983b96dd9b8b`.
Register `clrviddd.dll` as a Video for Windows `vidc`/`UCOD`
driver with `ICInstall` and open it with `ICOpen` in decompression
mode. Keep `clrviddc.dll` by the wrapper. The wrapper obtains
its codebooks through the driver module handle supplied by the
normal registration path. Use the `ICM_DECOMPRESS_GET_FORMAT`,
`ICM_DECOMPRESS_BEGIN`, `ICM_DECOMPRESS` and `ICM_DECOMPRESS_END`
messages to retrieve 24-bit BGR. The first three video chunks of
the 512 × 272 vendor sample also decode through this path and
produce combined BGR SHA-256
`2bb1221fb800195b0dd566475254726d4f74d18eca2ff602d5a369205fb15a0e`.
[Archived Windows decoder](https://samples.ffmpeg.org/V-codecs/UCOD/official_UCOD/).

Given a version-5 header and any of these authored inputs, when
decoded by either implementation, then the visible picture matches
that oracle's reference. Changing both version words to another
value in 0 through 4 while retaining the version-5 intra packet
did not reproduce the expected picture. The other selector rows,
native encoder rate control and playback in the original QuickTime
component remain unverified.

## QuickTime UCOD authoring

The original flattened `jgc.cv.mov.windows` and `CLV1_tony.mov`
both declare `UCOD` in 170-byte visual sample entries. Their sampled
video packets begin directly with `22` or `00`. The sampled intra
packets' big-endian size at offsets 1 through 4 equals their
sample length. Preserve the entire visual sample entry when
remuxing an original recording.
[Original QuickTime sample](https://samples.ffmpeg.org/V-codecs/UCOD/),
[additional QuickTime samples](https://samples.ffmpeg.org/V-codecs/UCOD/noextradata/).

For fresh files in the tested profile, use a standard 86-byte
QuickTime visual sample entry with type `UCOD` and append one
118-byte `glbl` child. Its payload is bytes 40 through 149 of the
corresponding 150-byte AVI format record. The little-endian tile
side is therefore at payload offset 94. Copy each intra or
predictive packet into its own QuickTime sample with the same
bytes. Mark the intra samples in the sync-sample table.

Remux each of the eight version-5 AVI fixtures with its intra
sample marked as a keyframe in the AVI index using
`ffmpeg -v error -i input.avi -c:v copy -an -tag:v UCOD output.mov`.
FFmpeg 9.1 reconstructs the same planar bytes as from the AVI
fixtures and preserves the keyframe flags. The managed decoder
also returns the same planar bytes
when given the 110-byte `glbl` payload as its codec configuration.
A reader receiving the whole visual sample entry must extract this
payload before selecting the tile side. In particular, the
32-pixel fixture requires the stored value 32 even though the
legacy visual sample entries above use the 16-pixel default.

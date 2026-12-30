# Source 2 compiled texture (`.vtex_c`)

Issue #777. A compiled texture contains its encoded mip chain or embedded image,
texture descriptions and optional resource compiler metadata. The checked
standalone authoring profile uses one DATA block. Native resources can also
carry REDI/RED2 and other blocks describing the source art and compiler inputs.

## Sources

- **Rung 1:** ValveResourceFormat (MIT) — `Resource/Resource.cs` (resource header, block table),
  `Resource/ResourceTypes/Texture.cs` (VTEX header, extra data, compressed mip sizes, level sizes,
  display size, embedded images), `Resource/Enums/VTexFormat.cs`, `VTexExtraData.cs`,
  `VTexFlags.cs`. Converted; see THIRD-PARTY-NOTICE.Source2Texture.txt.
- **Oracle:** ValveResourceFormat's test textures (`Tests/Files/Textures`, 46 files), decoded locally;
  not committed.
- Repository code: `Lz4Block`, `ZstdCodec`, PNG/JPEG/WebP readers, shared block decoders.

## Layout (little-endian)

```
0x00 u32 resource size  u16 header version (12)  u16 resource version  u32 block-table offset (from 0x08)  u32 block count
block table: count × (char type[4], u32 offset (from this field), u32 size)
```

The resource size is the number of bytes before the trailing texel stream in
the checked carriers. The actual length includes that stream. The `DATA`
block holds the texture header and its extra data, ending immediately before
the first texel byte. Put other resource blocks before DATA when laying out
new data, or retain the producer's block positions where their sizes permit.
Resource version ≥ 1 uses texture header version 1.

```
+0x00 u16 version (1)  u16 flags (0x10 cube, 0x20 volume, 0x40 array, …)  f32 reflectivity[4]
+0x14 u16 width  u16 height  u16 depth  u8 format  u8 mip count  u32 picmip
+0x20 u32 extra-data offset (from this field)  u32 extra-data count
extra data: count × (u32 type, u32 offset (from this field), u32 size)
  type 3 metadata: u16, u16 display width, u16 display height
  type 4 compressed mip sizes: u32 method (0 none, 1 LZ4 block, 2 Zstandard), u32 offset (from this field), u32 count, count × i32
```

Resource version 0 (with an `NTRO` block): `u16 width, height, depth, i8 format (0 RGBA8888, 5 I8,
13 DXT1, 15 DXT5), u8 mips, u32 picmip, u16 multisample, u16 flags (shifted four bits up)`.

The legacy header then has four binary32 reflectivity values. The checked
legacy codes are 0 for RGBA8888, 5 for I8, 13 for DXT1 and 15 for DXT5.
ValveResourceFormat reads fresh version-0 instances of those four codes
with DATA alone. Carry the original NTRO data when rewriting a legacy file.

```mermaid
flowchart LR
  A[Resource header] --> B[Block table]
  B --> C[Optional compiler and reference blocks]
  B --> D[DATA header]
  D --> E[Optional extra data]
  E --> F[Texel stream begins at the end of DATA]
  F --> G[Smallest to largest mips or one embedded image]
```

### Mips, texture geometry and stored formats

Level zero is the largest mip. For level `i`, use `max(1, width >> i)` and
`max(1, height >> i)`. Volume depth shrinks by the same rule. Array depth
remains the layer count. Multiply depth by six for cubes. At each level
store layers first, then faces within each layer in `+X, −X, +Y, −Y, +Z, −Z`
order. Store each slice in row order. For the block formats, round each
mip's width and height up to whole 4 × 4 blocks. The stored depth of a
block-format mip is padded to four whenever its calculated depth is two
or three. Count those bytes in the mip before storing the next level.
For raw formats, multiply the mip's dimensions and unpadded slice count
by the bytes per pixel. Levels are stored smallest first, with no gaps.

The compressed mip size table is indexed largest first. For LZ4, write a
raw LZ4 block for a smaller payload. Store an uncompressed level if the
block would not be smaller, and put that uncompressed length in the table.
Some levels can be compressed while others remain uncompressed. The LZ4
block expands to the entire mip, including all its slices and any block
padding. ValveResourceFormat 21.2 recognizes compression method 2 but
refuses Zstandard-compressed mips. Its decoded-byte checks below cover
method 1 and uncompressed levels.

| Format codes | Stored texel representation |
| --- | --- |
| 1, 23, 25, 27 | 8 bytes per 4 × 4 block of DXT1, ETC2, R11 EAC or BC4, respectively. |
| 2, 19, 20, 21, 24, 26 | 16 bytes per 4 × 4 block of DXT5, BC6H, BC7, BC5, ETC2 with EAC alpha or RG11 EAC. |
| 3, 32, 33 | One byte per I8, A8 or R8_UNORM sample. |
| 4, 28 | Four bytes per pixel in RGBA or BGRA channel order. |
| 5, 6, 7 | Little-endian unsigned 16-bit samples with one, two or four channels. |
| 8, 9, 10 | Little-endian binary16 samples with one, two or four channels. |
| 11, 12, 13, 14 | Little-endian binary32 samples with one through four channels. |
| 22 | Intensity then alpha, one byte each. |
| 31 | One little-endian uint32 per pixel. |
| 15, 17 | Complete JPEG bitstream. |
| 16, 18 | Complete PNG bitstream. |
| 29, 30 | Complete WebP interchange file. |

For embedded images, write one image with `mip count=1` and `depth=1`.
JPEG extends to the end of the stream, PNG through IEND, and WebP to the
end of its RIFF container. There is no separate per-mip header in the
checked fixtures. Both codes of each image family carry the same embedded
image bytes.

### Texture metadata

| Flags | Meaning |
| --- | --- |
| `0001`, `0002`, `0004` | Clamp hints for S, T and U. |
| `0008` | No level-of-detail selection hint. The file can still contain multiple mips. |
| `0010`, `0020`, `0040` | Cubemap, volume, and array. Cubemap and array can be combined. |
| `0080`, `0100` | Panorama color dilation and conversion to YCoCg DXT5. |
| `0200`, `0400` | Create a linear API texture and virtual texture flags. |

Extra records start at the offset from the field at DATA+`0x20` if the
count is nonzero. Each entry's payload offset is relative to that entry's
offset field. Write their payloads inside DATA. The minimum checked DATA
block is 40 bytes. Preserve opaque extra records, compiler dependencies
and resource references when rewriting, including the compiler's inputs,
flags and source-file digests. Computation of fresh native dependencies
and all options for flags beyond the checked profiles remain open.

| Extra type | Payload |
| --- | --- |
| 1 | Fallback image bytes. Preserve the supplied record. |
| 2 | Sprite sheet. See below. |
| 3 | Display metadata. The checked 128-byte form contains a zero u16, u16 display width, u16 display height, i16 motion-vector maximum distance, four binary32 range minima, four binary32 range maxima, and 88 padding bytes. Preserve supplied padding. |
| 4 | Mip size and compression fields from the header table above. Place the length array after the 12-byte prefix with relative offset 8 from the pointer field. |
| 5 | Cubemap spherical harmonics. A relative u32 offset, u32 count, then the binary32 coefficients. With the array immediately after the prefix, its offset from the first field is 8. The checked cube profiles carry 27 coefficients. |

The display rectangle is a crop of the decoded stored image, with the
stored-width stride. VRF 21.2 accepts the rectangle metadata and returns
exact stored mips, but its direct export of the cropped 64 × 32 RGBA vector
uses the cropped width as row stride. It produces shifted rows in the
63 × 31 PNG. Compare this profile against the complete stored rows before
cropping. A display rectangle of 1 in an axis takes effect in VRF only
when the corresponding stored dimension is 4.

#### Sprite sheets

The extra type 2 payload starts with a signed 32-bit offset to the sequence
array relative to the payload start, then a 32-bit sequence count. The
sequence headers are 32 bytes each. A sequence consists of u32 ID, four
one-byte booleans for clamp, alpha crop, no color and no alpha, i32 frame
array offset, u32 frame count, binary32 total duration, i32 name offset,
i32 float parameter array offset, and u32 parameter count. All offsets
after the initial sequence-array pointer are relative to the field holding
the offset. Strings are NUL-terminated UTF-8. Each float parameter uses
an i32 name offset followed by the binary32 value.

A frame header is binary32 display duration, i32 image-array offset, and
u32 image count. Each image record is eight binary32 values giving the
cropped UV minimum and maximum, then the uncropped UV minimum and maximum.
Each vector is U followed by V. Durations are in seconds. Sequence and
frame arrays are ordered, and each sequence can have its own timing,
behavior flags and parameter list. A two-sequence checked vector uses
IDs 7 and 11. Sequence 7 has durations 0.25 and 0.5 seconds and two image
rectangles in the first frame. Sequence 11 has one 1-second frame. The
first sequence has float parameter `scale=0.5`. ValveResourceFormat read
all metadata values and rectangles exactly.

Decoded: DXT1 (alpha dropped, as ValveResourceFormat does), DXT5, ATI1N (BC4, grey), ATI2N (BC5), BC6H,
BC7, ETC2, ETC2_EAC, R11_EAC (grey), RG11_EAC, I8, IA88, RGBA8888, BGRA8888, R8, R16, RG1616,
RGBA16161616, R16F, RG1616F, RGBA16161616F, R32F, RG3232F, RGB323232F, RGBA32323232F, R32_UINT
(clamped), and the embedded formats. Images: one per depth slice, six per cube layer; level 0,
cropped to the display size.

## Detection

No magic: `MatchesSignature` (detection priority 900) requires header version 12, 1–64 blocks with
upper-case or digit type names inside the file, a `DATA` block and a VTEX header that passes the
format checks.

## Refused

- `NotSupportedException`: A8 (ValveResourceFormat does not decode it either); legacy formats other
  than the four above.
- `InvalidDataException`: everything outside the file, unknown versions/formats/compression
  methods, mip counts outside 1–16, mip chains longer than the data, compressed levels that cannot
  expand to their size.
- Not applied: the REDI/RED2-driven post-processing ValveResourceFormat performs when exporting
  (YCoCg to RGB, HemiOct and DXT5nm normal reconstruction, normalisation); such textures are
  returned with their stored channels.

## Verification

ValveResourceFormat's 46 test textures (commit e0af66cba15ca08a774b13d6f4e0512e60c44e85) all read
and decode. Compared with the PNGs stored beside them: BGRA8888, DXT1 cube, DXT5, JPEG_DXT5 and ATI1N
are identical, ATI2N within 1, BC7 identical except in its 70 mode-1 blocks, where this decoder
agrees with a decode written from the BPTC tables and the stored PNG is off by up to 40. Other
known differences: `RGBA8888_red_large`'s stored PNG has red and blue
swapped against ValveResourceFormat's current decoder (and its name), which this reader follows;
the PNG-embedded sample differs only in the colour of fully transparent texels, which are taken from
the embedded PNG as is; `279115896_png` differs in alpha because the repository PNG reader ignores
the `tRNS` colour key of RGB PNGs. These files belong to ValveResourceFormat's test suite and are not
committed; the tests use synthetic resources.

## Unverified

- BC6H, ETC2 and R11/RG11 EAC textures decode but have no reference PNG to compare with.
- Native resource compiler acceptance, dependency generation, other legacy pixel formats, and
  Zstandard-compressed mips need further authoring evidence.
- The REDI/RED2 post-processing listed under Refused is not applied.


## Authoring acceptance

[ValveResourceFormat 21.2](https://github.com/ValveResourceFormat/ValveResourceFormat/tree/21.2)
read all 23 stored mip buffers byte for byte from the seven independent
fixtures below. It verified the declared resource section length plus the
texel length against the file length. In the LZ4 vectors, even mip indices
use compressed blocks when smaller and odd indices use raw bytes.

| Fixture | Shape and format | Raw mip sizes, largest first | Stored mip sizes, largest first |
| --- | --- | --- | --- |
| `flat` | 37 × 19 × 1 RGBA8888 | 2812, 648, 144 | 2812, 648, 144 |
| `lz4-mixed` | 64 × 32 × 1 RGBA8888 | 8192, 2048, 512, 128 | 1599, 2048, 89, 128 |
| `array` | 19 × 11 × 3 BGRA8888 | 2508, 540, 96 | 2508, 540, 96 |
| `volume` | 16 × 12 × 5 RGBA8888 | 3840, 384, 48, 8 | 613, 384, 21, 8 |
| `cube` | 11 × 11 DXT1, one cube | 432, 192, 48 | 56, 192, 29 |
| `cube-array` | 12 × 12 DXT1, two cubes | 864, 384, 96 | 98, 384, 30 |
| `bc1-array` | 13 × 7 DXT1, three layers padded to four | 256, 64, 32 | 256, 64, 32 |

Set the four reflectivity floats to `(0.25, 0.5, 0.75, 1)` and Picmip0Res
to zero. In the raw fixtures, each stored four-byte texel is
`((floor(x/8)+3*y+i) mod 256, (11*s+57) mod 256, (31*i+79) mod 256, 255)`,
where `s` is the slice and `i` the level index. The DXT1 fixtures use
identical blocks within each slice. The first RGB565 endpoint cycles through
`f800`, `07e0`, `001f`, `ffff` by `(s+i) mod 4`, the second is zero, and
all indices are zero. The checked LZ4 lengths are from liblz4 1.11.1.
Other valid blocks may have different lengths and preserve the same raw
mip bytes. The two cubes also verify the spherical-harmonic array with
coefficient `j/16` for `j=0…26`.

The CLI extracted the embedded JPEG, PNG and WebP inputs byte for byte
from both type codes in each family. The 8 × 4 legacy authoring fixtures
verified one mip each for the four legacy codes above. A writer can
serialize these carrier and metadata profiles independently of adding a
texel encoder for every format. Native engine playback, wider format and
flag combinations, source compiler dependency checks, and editable
fallback, virtual texture and engine-specific data remain open.

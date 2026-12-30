# Melco DesignShop OFM projects

Issue #1100. OFM has a compound-file layout, two RIFF forms, and hybrid
files that combine both layouts. The verified authoring profiles preserve an
editable project and replace its preview or an existing XML title. The compound
archive can also contain expanded stitch records. Keep preserved design data
and output preview data in their respective streams.

```mermaid
flowchart LR
  A[Compound OFM] --> B[Compound streams]
  C[Standalone OFM8 or OFM9] --> D[RIFF form and chunks]
  E[Hybrid OFM] --> B
  E --> D
  D --> F[Project data and optional machine chunks]
  E --> G[Trailer with absolute RIFF offset]
```

## Compound streams

Use [MS-CFB](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-cfb/)
major version 3 with 512-byte sectors for the checked compound profile. The
observed root class ID is `48d026f3-c031-11d1-8fab-00a0c96e3856`.
Preserve storage metadata and both ordinary and unrecognized streams.

| Root stream | Contents |
| --- | --- |
| `EdsIV Object` | Little-endian MFC object archive with the design, defaults, palette and optional expanded stitches. |
| `Design Icon` | Little-endian u32 value `4`, then the complete Windows BMP including `BM` and its file header. |
| `Design Status` | 130 bytes in the original examples. The first u32 is 4. The remainder is the status layout below, with the original values and padding. |
| `McJob` | Optional machine settings. Preserve the full stream. |

The native icon examples include 74 × 65 and 150 × 150 indexed images.
They use eight-bit bottom-up BMP, `BI_RLE8`, a full 256-entry RGBQUAD
palette and `bfOffBits=1078`. The 150 × 150 examples use zero in the
BMP image-size and palette-count fields. The BMP file size is its
actual byte length. Set the compound stream size to four plus that length.
For structural writes use normal FAT sectors for streams of 4096 bytes
or more and MiniFAT for shorter streams, as specified by MS-CFB.

### Expanded stitches in the compound archive

The [MFC archive format](https://learn.microsoft.com/en-us/cpp/mfc/tn002-persistent-object-data-format)
uses u16 `ffff` for a new class, followed by its u16 schema, u16 ASCII
class-name length and that many bytes of class name. Subsequent objects can
refer to an existing class index. Preserve the archive class and object
references. The class reference `809c` occurs for subsequent `CExpStitch`
records in the checked files and depends on the earlier archive contents.

In the checked schema-2 `CExpStitch` objects, a ten-byte prefix precedes
the name. The prefix is `06` followed by nine zeros. The name is an MFC
Unicode string with `ff fe ff`, a one-byte count and that many UTF-16LE
characters. The observed name is `Expanded`. After the name are ten
little-endian 32-bit properties and one 16-bit property. The observed
values in order are `0, 0, 0, 0, 1, 1, 1, 0, 64, 64, 0`. Keep these
fields from a source object when editing its stitch records. Next is
an unsigned little-endian 32-bit point count, then five bytes per point.
The header with the `Expanded` string uses 76 bytes before the first point,
counting from just after the archive class introduction or class reference.

Each record is a function byte and two signed big-endian 16-bit absolute
coordinates, X then Y. The unit is 0.1 mm, with Y increasing upward.
Function 0 carries a sewn point. The first point of a run can also be the
position to travel to before sewing. Function `20` occurs at the start of
some runs as a trim marker, with both coordinate fields zero in the checked
records. Function `04` occurs during travel in the BravoPass project.
Preserve these and any other native function bytes and their coordinates.
A separate `CColorChange` object marks a color change. It has the same
common property fields and a Unicode `Color Change` name in the checked
profile. Stitch count fields in `Design Status` describe the saved design
and can differ from the sum of some exported event categories.

The [libembroidery reader](https://docs.rs/crate/libembroidery-sys/0.1.2/source/libembroidery/format-ofm.c)
reads the schema-2 point packing and covers the start-of-run stitch and trim
conventions. The checked publisher projects contain 5–142 expanded runs.
Their sewn positions agree in order with the paired EXP or DST exports,
with extra travel placements and a few added or removed points in the
exports. `CWalk`, `CColumn1`, `CCmplxFill` and other editable classes may
carry geometry without expanded points. Fresh object archives need verified
serialization for the selected classes, archive schemas and cached settings.
The compound preview profile retains those bytes.

## RIFF OFM8 and OFM9

Write ASCII `RIFF`, a u32 little-endian length and the form code `OFM8`
or `OFM9`. The length counts the four-byte form code and all chunks.
Each chunk has a four-byte tag, a little-endian u32 payload length and
exactly that many bytes. The next chunk begins immediately, including after
an odd-length payload. This rule also applies to nested chunks in `LIST`.
Do not add conventional RIFF alignment padding. Preserve chunk order,
repeated chunks, and omitted versus present-empty data.

### Hybrid locator

In a hybrid, write a complete compound file first, with its normal sector
alignment. Append the RIFF form at the next byte boundary of that compound
file. The RIFF starts immediately after a complete CFB sector in all checked
hybrids. An additional 20-byte `trlr` record follows the declared RIFF end
and is outside its size. The record is `trlr`, u32 length 12, u32
`0x6ad73c9e`, u16 version 9, u16 variant, and u32 absolute offset of the
`RIFF` signature, all little-endian. Variants 1 and 2 occur. Preserve both
version words and regenerate the absolute offset from the new compound size.
Read the trailer at the file end when finding the modern half. Bare compound
and bare RIFF files omit this trailer in the checked examples.

The current DesignShop shell reader uses `thmb` in an OFM8 hybrid when that
chunk is present. If `thmb` is absent, it can read the compound `Design Icon`.
The shell continues to use the RIFF PNG after a compound-only edit. In the
checked OFM9 hybrids, the shell reader continued to display the compound
preview after a PNG-only edit. Keep both previews consistent in a hybrid.

### Project and machine chunks

| Tag | Payload |
| --- | --- |
| `vrsn` | Observed eight bytes of UTF-16LE version text without a terminator. Examples include `8.00`, `9.00`, `10.0` and `11.2`. Preserve original text and omission. |
| `note` | Optional standalone project note stored as an MFC Unicode string. The 51 examples have `ff fe ff`, a one-byte count and that many UTF-16LE code units with no extra terminator. The note text is stored separately from `proj`. |
| `thmb` | Complete PNG from its signature through IEND. Checked thumbnails include RGBA and non-square dimensions. |
| `proj` | u32 uncompressed byte count, u32 IEEE CRC-32 of the uncompressed bytes, then one complete zlib stream. Length and CRC include all decoded bytes, including any BOM and original line endings. |
| `exp ` | Stored machine expansion. Standalone samples can use conventional Melco EXP commands. Some hybrid samples include additional `80` controls. Preserve the existing payload and its position for project-only edits. An empty chunk is valid. |
| `clrs` | u32 palette count, then that many four-byte `R G B 00` entries. The checked legacy RIFF palettes each have 150 entries. |
| `clri` | u32 thread count followed by that many thread entries and one four-byte background color. Each entry contains `R G B 00`, a u32 catalog number, NUL-terminated UTF-16LE chart name and NUL-terminated UTF-16LE color name. Empty names and a zero thread count are valid. |
| `st32` | 126-byte design status. See below. |
| `LIST` | Four-byte list type then contained chunks. Keep unknown records and list order. |

Common `LIST` types include `amya` for machine settings and `imgs` for
imported images. The `amya` lists contain `job `, `mc1 `, and optionally
`LIST` of type `cseA` and `cseq` configuration records. Preserve those fields.
In an `imgs` list, each `img ` chunk contains a u32 byte count followed by
that many image bytes. Multiple image records and a zero-length image payload
were verified. The image length and the chunk length differ by four bytes.
Preserve image order so the project retains its image associations.

The status payload starts with a u32 design event count, followed by ten
opaque bytes and another u16. At offset 16 are four signed 32-bit bounds in
X-minimum, Y-minimum, X-maximum, Y-maximum order. Three signed 32-bit
fields follow. At offset 40 is a u32 color-block count, then two opaque bytes.
At offset 46 are 20 u32 event counts for individual color blocks, with
zero in unused slots. A design can have more than 20 color blocks.
For example, the 20 stored counts in `STEEPLECHASE.ofm` sum to 12056,
with 22 blocks and 13678 total events. Preserve the status values and
machine data in title or preview edits.
The mapping from the design event count to the rendered EXP commands varies.

### Editable XML form

The inflated project typically begins `ef bb bf` and has a `Project`
root. Common top-level children include `DefaultStyle` and `DesignList`.
The checked projects use `Group` children with `DesignType`, `Title` and
`ObjectList`. Shape objects have class-specific element names, style values,
entry and exit coordinates, and ordered point paths. Keep element and attribute
names, order, coordinate units, styles, and unknown nodes when changing the
existing `Group/Title`. `ProjectSettings`, `Background`, `LogicalPalette`,
`Grid` and `HoopData` occur in full files. Project text can contain bytes
outside strict UTF-8 despite the BOM. An original publisher file contains
byte `a4` in a `TextString` value. Preserve original bytes for structural
round trips, including projects that fail strict XML parsing.

## Acceptance vectors

The [DesignShop 11.3.88 installer](https://downloads.melcocloud.com/Release/DesignShop11/11.3.88.0/DesignShop-11.3.88.0.exe)
has SHA-256 `94f2be17f487f7891c3c2c582a689b399e36a8ff8d1849757be724eb9f1e81a2`.
Its Symbols directory contains 499 OFM files, including 485 RIFF forms
and 178 hybrids. The Designs directory adds 1658 OFM files, including
1044 RIFF forms and 992 hybrids. Each of the 1529 RIFF forms has exact
chunk boundaries, a complete `proj` zlib stream with matching length and
CRC, and a valid PNG thumbnail.
Seven additional hybrids, including the [Melco BravoPass test design](https://melco.zendesk.com/hc/en-us/articles/10233804076045-BRAVOPASS),
[the PRONOM Sizer sample](https://github.com/thorsted/PRONOM_Research/blob/13ff7bf428715679053b1e552fff1bf79fa3062c/Submissions/Complete/Melco/Samples/Sizer10-s01.ofm)
and [the Naan Designs exports](https://www.naandesigns.com/sample), can reserialize
exactly when retaining the compressed chunk bodies.

| Checked RIFF profile | Count in Symbols | Chunk sequence |
| --- | ---: | --- |
| Standalone OFM8 compact | 197 | `proj thmb` |
| Standalone OFM8 full | 79 | `vrsn thmb proj exp clrs st32 LIST` |
| Standalone OFM9 compact | 31 | `proj thmb` |
| Hybrid OFM8 | 132 | `vrsn thmb proj exp clri st32 LIST` |
| Hybrid OFM9 full | 41 | `proj thmb exp clri st32` |
| Hybrid OFM9 compact | 5 | `proj thmb` |

The rows describe the Symbols directory. The Designs directory also
includes 50 standalone OFM8 notes and one hybrid OFM8 note, all immediately
after `vrsn`. The two files with an `imgs` list put it between `proj` and
`exp `, and retain their later machine list.

For the OFM8 replacement PNG, use 137 × 109 RGBA pixels. Use
`(231, 24, 16, 255)` when both `x < 68` and `y < 54` have the same truth value,
and `(12, 189, 238, 255)` otherwise. Write `Format Probe` in the first title
in the compact `Pentagon.ofm` and the full `Bows In Satin.ofm` and
`7mm Sequin.ofm` examples. Recompute the zlib count and CRC for each edited
project. The vendor shell reader renders the same 150 × 150 icon from all
three replacements, with solid copies of both colors in the quadrants.
It renders the same icon from the relocated BravoPass hybrid with the new
PNG and title. The Sizer10 hybrid with the relocated RIFF and no `thmb`
correctly uses the replacement compound BMP. In that case the replacement
BMP is 150 × 150 with the same two quadrant colors, split at 75 on both axes.
The vendor thumbnail pixels exactly match the decoded palette raster.
The same result is obtained from a bare Sizer10 compound rewrite with a
1984-byte MiniFAT icon stream, and from bare Sizer10 and BravoPass compound
rewrites with 7286-byte regular FAT icon streams. The two BMP encodings
differ in RLE packetization. They produce identical 150 × 150 RGB bytes, with
SHA-256 `917e0375564e699700909f2d330344498e49d95002309ded91c5af985b7d8da6`.

The original and rewritten `Border Squares.OFM` standalone OFM9 files
have valid chunks and PNGs. The vendor shell reader gives no icon for either
in this check. Two rebuilt OFM9 hybrids with relocated RIFF forms also
give no shell icon. Full DesignShop editor acceptance, native machine
playback, fresh machine settings, other
archive schemas, and general wireframe creation need their own evidence.
The original `FEB03.ofm` compound preview remains covered by the repository's
optional original-file test.

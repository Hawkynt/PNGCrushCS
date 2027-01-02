# Bitmap resources in legacy design files

Just Buttons 2.0 templates and Zoner Callisto 2 drawings carry complete BMP
files. A BTN can have an image per object and can have no bitmap at all.
The resource in the checked ZMF is a document preview. The write input is
an editable template or drawing with its original metadata and resources.

## Just Buttons 2.0 templates

A BTN starts with a little-endian 32-bit section count. Section zero
contains the common button configuration. Section one holds editable objects
for frame one, and additional sections hold successive frames. Section
indices determine frame order. A section starts with a little-endian 32-bit
row count. Each row begins with a little-endian 32-bit tree depth followed by
one complete Delphi component stream. The root depth is zero, and each row
belongs to the nearest preceding row one level shallower. In the checked
templates, depths range from zero through four and follow preorder traversal.
Rows in a section have no enclosing length, offset table, footer, or padding.

```mermaid
flowchart LR
  A[Section count] --> B[Common button section]
  B --> C[Frame one section]
  C --> D[Further frame sections]
  C --> E[Row count and rows]
  E --> F[Depth and TPF0 component]
  F --> G[Typed properties]
  G --> H[Optional complete BMP as Text]
```

### Component records and property values

The row component starts with ASCII `TPF0`, a short class name, and a short
component name. A short string contains one unsigned length byte followed
by exactly that many bytes. For each property, write a short property name
and the typed value. A zero-length name ends the property list. The component
child list then ends with another zero byte. BTN stores the inspector tree
using the external depths, and the checked components have no nested Delphi
children. Preserve case, property order, explicit values and omissions.
Preserve non-ASCII text bytes using the originating Windows code page.

| Value tag | Wire encoding used by BTN 2.0 |
| --- | --- |
| `01` | List of typed values terminated by byte `00`. A selection list such as `Items.Strings` contains short string values. |
| `05` | 10-byte little-endian extended floating-point value. Used in numeric limits. |
| `06` | Short string. Stores text, numbers displayed as text, and short bitmap-valued `Text` properties. |
| `09` | Boolean true, with no following bytes. |
| `0b` | Set of short strings terminated by an empty short string. |
| `0c` | Long string. A little-endian 32-bit byte length followed by the raw bytes. Graphic rows carry larger BMPs this way. |
| `0e` | Collection. Each item starts with `01`, followed by short-name/typed-value properties and an empty-name terminator. Byte `00` ends the collection. |

These are the value tags present in the checked 2.0 project corpus.
Other Delphi streams can have additional types and child components.
The [Delphi component stream documentation](https://docwiki.embarcadero.com/Libraries/Alexandria/en/System.Classes.TWriter)
and [Free Pascal's binary object reader](https://www.freepascal.org/daily/doc/rtl/classes/tbinaryobjectreader.html)
cover the component representation. Decode the lengths and tags before
editing data. The byte sequences `BM` and `TPF0` can occur inside values.

### Editable settings and images

The checked rows use the classes `TdxInspectorTextRow`,
`TdxInspectorTextSpinRow`, `TdxInspectorTextPickRow`,
`TdxInspectorTextCheckRow`, `TdxInspectorTextButtonRow` and
`TdxInspectorTextGraphicRow`. Preserve the exact component names and the
trees around them. A row's `Text` supplies its current value, and other
properties give the allowed choices and the inspector presentation.
`Caption` is the row label. For a button text object, the rendered caption
is the `Text` value in its `Button_Text_N_Caption` row. The parent row's
label can also show that caption. Retain the parent's class and properties.

| Row name or family | Stored setting |
| --- | --- |
| `Btn_Shape`, `Btn_Width`, `Btn_Height` | Shape choice and decimal pixel dimensions. |
| `Btn_BackgroundColor`, `Btn_Fill_StartingColor`, `Btn_Fill_EndingColor`, `Btn_Outline_Color`, `Btn_Shadow_Color` | Delphi color text such as `clWhite` or `$00CAFFFF`. In the numeric form the low byte is red, then green, then blue. |
| `Btn_Fill_Style`, `Btn_Gradient_Direction`, `Btn_Fill_Image` | Fill source, gradient direction, and optional fill bitmap. Preserve choice spelling and capitalization. |
| `Btn_Outline_*`, `Btn_Shadow_*`, `Btn_Bevel_*` | Outline, shadow and bevel settings, including color, depth, direction and Boolean text. |
| `Button_Text_N_*` | Named text object with caption, alignment, font, position and rendering attributes. |
| `Button_Graphic_N_*` | Named graphic object with decimal `Left` and `Top`, `True` or `False` transparency, and image bytes in the `_Image` row. |
| `Animation_Properties_N_DelaySpeed`, `Animation_Properties_N_ReplaceMode` | Decimal delay value and replacement choice. The checked choices are `Do Not Remove`, `Previous`, and `With Background Color`. Keep the integer in its stored units. |

A bitmap-valued `Text` in a `TdxInspectorTextGraphicRow` contains a
[Windows BMP](https://learn.microsoft.com/en-us/windows/win32/gdi/bitmap-storage)
including the 14-byte `BITMAPFILEHEADER`. Its `bfSize` is the full payload
length, and `bfOffBits` is relative to the start of the BMP. No additional
class-name prefix, Base64 encoding or terminating NUL belongs to these
bytes. The stream tag and length describe the entire BMP. Treat these bytes
as binary even when the value tag is a Delphi string. A graphic row with
no `Text` occurs in the original sample. A BTN header and object layout
can be valid with no image data, as in the original `new.btn`.

The checked writer profile replaces a graphic row's BMP, updates the Delphi
length and BMP fields, and copies surrounding component data. Full-palette
8-bit, 24-bit and 32-bit uncompressed, bottom-up BMPs worked in the original
application. For the checked 8-bit profile use a full 256-entry RGBQUAD
palette, followed by rows padded to four-byte boundaries. A 146-byte BMP
with two palette entries and `biClrUsed=2` came back from Save As with the
same bytes under tag `06` instead of `0c`; the full palette profile retained
both its bytes and tag `0c`. Alpha rendering semantics, other BMP variants
and Just Buttons 1.x/3.x/4.x project dialects remain open. The display labels
and other design attributes define more combinations than these replacement
vectors cover.

### Acceptance vectors

The [archived Just Buttons 2.0 trial](https://ftpmirror2.infania.net/pub/simtelnet/win95/graphics/justbtns.exe)
contains `new.btn` and `AnimatedCrab.btn`. The installer SHA-256 is
`74acfdedfcf71f7c04548aac281cb571c103c10990859616e9f90a566c0fd460`.
Both original files and the checked fresh templates reserialize byte for
byte with their original property values and order.

| Original | Size | Sections and row counts | SHA-256 |
| --- | ---: | --- | --- |
| `new.btn` | 8,083 | 2 sections, 24 and 28 rows, no BMP. | `8dd78b384c6ffe7de0708212275cefdb9213309083d1b65e860f1f5f9e6ed702` |
| `AnimatedCrab.btn` | 44,181 | 12 sections, 23 and 59 rows followed by ten sections of 9 rows. Ten 38 × 18 × 24 BMPs, each 2,142 bytes. | `39aeb2936bbc7976857c9ef163d3f90f477eaf1b22e07bb890fbb8429c0ab2e8` |

Given a single-frame template with a graphic object, set its editable
caption to `Format Probe` and replace its graphic row with a new BMP.
The original application opens the resulting project, shows the new
caption, and preserves the exact bitmap bytes listed below after Save As.
For true-color vectors use successive stored channels
`(15*x + 17*y + 27*c) mod 256` from `c=0` for blue, where `y=0` is the
bottom row. For the indexed vector use `(x+y) mod 2` with a 256-entry
grayscale palette and all reserved palette bytes zero.

| BMP dimensions and depth | Byte length | BMP SHA-256 preserved after Save As |
| --- | ---: | --- |
| 9 × 7 × 8 | 1,162 | `5fbaeeb7638b248a394c493c0d862a5b1fc12fff705dd587a0972fabe1d6ea3a` |
| 19 × 12 × 24 | 774 | `473e8302a68f618c1829a46b9359f49e473e707aae308ea47593cc68f9bb565e` |
| 19 × 12 × 32 | 966 | `4e38658e127d9ccacee800971d82028f33457b4570053fac47a3744a8c56b721` |

Given a multi-frame template, preserve the section order across a rewrite.
An edit to one image row changes that row's length and bytes, while the
other rows remain independently readable from the same section counts.

## AutoSketch 5–10 previews

The checked `.skf` dialects start with `0a 00 00 00 00 0b`, followed by
a short string with the format code. The byte order is little-endian.
Version 5 uses code `401` with no further strings before the first record.
The checked code `402`, `412` and `413` headers add three short strings
in order for application version, build and date. A short string is a
one-byte count followed by that many bytes. Preserve the strings separately
from the format code. An AutoSketch 9 compatibility save can carry code
`412` with application version `9.0`.

Each early record has a 32-bit type, 32-bit payload size and that many
payload bytes. The first is type 1 with a 56-byte payload in all ten
reference drawings. After exactly 56 payload bytes is the next record.
Type 2 carries a preview. Type 0 begins the drawing variables in the checked
files and can follow the type 1 record directly. Preserve the complete
prefix and drawing records when replacing a preview.

| Format code | Checked app versions | Preview record payload |
| --- | --- | --- |
| `401` | 5 | Complete BMP and 14 trailing bytes, or no preview record. |
| `402` | 6 | Complete BMP and 14 trailing bytes, or no preview record. |
| `412` | 7, or a 7/8 compatibility save from 9 | Complete BMP. The 7.0 files with a preview have 14 trailing bytes. The compatibility save has no trailer. One 7.0 drawing has no preview. |
| `413` | 9, 10 | Complete BMP without a trailer. |

Use the BMP's own `bfSize` to identify its end. The outer type 2 length
includes any trailer. Original previews all have 256 × 188 pixels, 4 bits
per pixel, 16 palette entries, a 118-byte pixel offset and a 24,182-byte BMP.
The trailer bytes vary between producers and remain opaque. Replace the
BMP, copy the exact original trailer, and update the outer size. The next
record immediately follows the declared payload, including any trailer.
The original no-preview profile leaves the first type 0 record in place.

The [AutoSketch reference corpus](https://github.com/thorsted/PRONOM_Research/tree/853fdccfb660155adc9570ac1c8ef7ed882a3bf3/Submissions/AutoSketch/Samples)
contains ten SKF drawings. [NConvert 7.315](https://www.xnview.com/en/nconvert/)
locates the BMP by signature and decoded every RGB pixel of all seven
original previews and seven replacements
with a different size and depth. The replacement uses 37 × 19 pixels and
24-bit, bottom-up uncompressed BMP rows. Let `y=0` be the top row. Use
`R=(13*x+3*y) mod 256`, `G=(7*x+11*y) mod 256` and
`B=(3*x+17*y) mod 256`, with zero row padding. The three originals without a
type 2 record have no bitmap output. Native application acceptance and
authoring or editing the drawing objects remain open.

### QuickCAD `.cad` extension and legacy Drafix drawings

NConvert registers `qcad` for Autodesk QuickCAD thumbnails and `skf`
for AutoSketch thumbnails. It accepts the AutoSketch record layout above
under either suffix. Given any of the four checked AutoSketch format
codes with a validated type 2 record, writing the same bytes to `.cad`
selects its QuickCAD reader. For a replacement, use the same type 2
length, BMP and trailer rules as for `.skf`. In `.cad` form NConvert
recovered all seven original previews and seven replacements pixel for
pixel, and produced no raster output for the three no-preview drawings.
The original previews are 256 × 188 indexed BMPs. Each replacement has
37 × 19 RGB pixels with SHA-256
`6ced63bda40938a5887c92d8ee04474be418e663ad1b7a3abe2af1e26ddcdf99` in
top-to-bottom RGB byte order. The 412 fixture saved in the 7/8
compatibility mode also passed under `.cad`. This establishes the
thumbnail interchange behavior for the tested AutoSketch bytes.
Fresh Autodesk QuickCAD 7/8 saves and native application acceptance need
separate evidence. [XnView format identifiers](https://chmlib.com/help-en/Source/topic-misc/v-format.htm),
[AutoSketch and QuickCAD compatibility](https://www.cadforum.cz/cz/qaID.asp?tip=4446).

The 1995 Drafix QuickCAD 3.01 media includes 640 binary `.cad` drawings.
All start with byte `0A`, a nonzero little-endian 32-bit value, then
`0B` and a one-byte string length. The early header contains tagged
strings, each stored as a one-byte tag, a one-byte length and its bytes.
The `0B`/`0C` string pairs are `230`/`1.0` in 437 drawings,
`230`/`3.00` in 18, and `300`/`3.00` in 185. Tag `0E` reads
`Drafix Windows CAD`. The signed-number storage strings appear in tags
`13` and `14`. Keep these legacy drawing records opaque. No valid
standard BMP or DIB candidate was found in the 640 drawings, and
NConvert produced no previews. The `.cad` extension also applies to the
plain-text readmes on that disc. [Drafix QuickCAD 3.01 disc](https://archive.org/details/drafix_quick_cad_v3.01).

A Drafix Windows CAD 2.1a specimen starts `0A 81 00 00 00 0B 03 32 31
30` and has the same `0E` product string. An apparent `BM` inside the
header belongs to `IBM PC`. The sibling PNG is an external render.
NConvert reports no thumbnail for the original drawing. Require a
bounded BMP carrying a valid pixel offset and geometry within a
recognized preview record. [Drafix 2.1a reference archive](https://forum.qcad.org/t/drafix-cad-dfx-file-format-compatability/1604).

TrID independently distinguishes legacy Drafix from later QuickCAD
files sampled under the same extension. Its six-file QuickCAD definition
has `0A 00 00 00 00 0B 03` at byte zero, `2E` at byte 12 and a counted
`Build ` string at byte 14. These positions also occur in the checked
AutoSketch 7/8-compatible headers. Use version and record evidence to
select the thumbnail profile. [TrID CAD definitions](https://www.mark0.net/soft-trid-deflist-c.html).

## Zoner Callisto 2 preview

The checked version 2 `.zmf` uses an [MS-CFB](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-cfb/)
major version 3 compound document with 512-byte sectors. The root stream
`Callisto_doc.zmf` identifies this version. The reference root storage has
class ID `bf2e0e20-0910-11d0-9472-000044050e60`. The root stream `Preview.bmp`
contains the complete BMP beginning with its file header. The sample uses
an uncompressed, bottom-up, 120 × 90 pixel, 8-bit image with 256 RGBQUAD
entries. Its BMP size is 11,878, and its pixel offset is 1,078. Fetch the
resource through its compound directory and FAT chains.

The [original `stitek.zmf` drawing](https://www.zirafoviny.cz/modules/mydownloads/visit.php?cid=2&lid=3)
has SHA-256 `19d9f2606687c4e463068bfe674dac787dadee49b302786604a7fbc18d250e93`.
Its streams are as follows. Keep empty streams, paths and storage directory
properties, including class IDs and times. Preserve every stream outside the
preview intact when editing only the thumbnail.

| Stream | Bytes | Contents in the reference |
| --- | ---: | --- |
| `Header` | 104 | Drawing metadata. The first 32-bit word is 104 and the word at byte 12 is `0x12345678`. |
| `Callisto_doc.zmf` | 1,591 | Drawing payload. |
| `Callisto_pages.zmf` | 0 | Empty page stream. |
| `Comment.txt` | 0 | Empty comment stream. |
| `TextStyles.zmf` | 173 | Text style payload. |
| `Bitmaps/BitmapDB.zmf` | 36 | Bitmap database payload. |
| `Preview.bmp` | 11,878 | Complete BMP. SHA-256 `8c3101df7f8a6e2f8cf9f9e01654710ebdca9ca0d46e8e4f0aa0508e4164c03c`. |

The three nonempty `.zmf` streams start with their exact stream sizes as
32-bit little-endian integers and have complete zlib members starting at
byte 20. The uncompressed lengths are 14,182, 517 and 4 for the drawing,
text styles and bitmap database respectively. Each member has trailing
stream bytes. Retain the complete stream, including its header and trailing
bytes, during a preview edit.

For preview replacement, allocate the stream in the MiniFAT below 4,096
bytes or regular FAT sectors at and above 4,096 bytes. Set the directory
stream size to the new BMP length and serialize its chain and container
allocation data. The original drawing and two replacements were opened by
7-Zip, which recovered the seven named streams byte for byte. Pillow opened
the original 120 × 90 indexed BMP and both replacements, a 1,574-byte
25 × 20 BMP in the MiniFAT and a 32,454-byte 120 × 90 BMP in the FAT.
The generic repacks establish compound-stream conformance. NConvert 7.315
reads the BMP at byte 3,072 and rejects those repacks even with the original
root class ID.

For the checked NConvert interoperability profile, retain the original
compound directory entry order and metadata, and keep `Preview.bmp` in
contiguous regular FAT sectors at its original start sector. The sample's
first preview sector is 5, at byte 3,072. An equal-size edit can update it
in place without changing the directory. A shorter regular stream can
release sectors after its new end. If a larger preview needs sectors
occupied by other objects, shift the affected sectors and update their FAT
links and directory starts. The smallest checked regular replacement was
7,734 bytes. The 32,454-byte replacement decodes exactly when contiguous
and produces wrong pixels in NConvert when only its tail is in a later
fragment, although 7-Zip extracts the correct fragmented stream. A reader
can use the directory and FAT chains to handle the fragmented case.

| Interoperable preview | BMP SHA-256 |
| --- | --- |
| 120 × 90 × 8, original chain and new palette and pixels | `10dda36e7f3972c854ba08fa1e31db771396a2d0a6fe7c4844c3e9736aea9dc1` |
| 64 × 40 × 24, shorter regular FAT chain | `840784377b00fe81bfdd92f4adc0768aa8fa175c66c635665bdb27175bc2acbb` |
| 120 × 90 × 24, longer contiguous FAT chain | `cc83a6b865f0cd88fb276c8fd4f6ac4b08606492b5aa9d48b2737af906b59a87` |

All three replacements decoded exactly in NConvert. The resized files
retained all other stream bytes. The 8-bit palette has red, green and blue
components `(13*i) mod 256`, `(7*i) mod 256` and `(17*i) mod 256`, with
reserved bytes zero. The stored index is `(5*x+3*y) mod 256` for `y=0`
at the bottom. The 24-bit vectors use the same RGB formula and row order
as the AutoSketch replacements. The Callisto application's own acceptance,
MiniFAT preview interoperability and fresh drawing-object authoring remain
open.

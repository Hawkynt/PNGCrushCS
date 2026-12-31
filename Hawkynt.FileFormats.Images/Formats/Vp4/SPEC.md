# Husqvarna Viking / Pfaff VP4

Issue #1096. VP4 stores a flattened sequence of stitch blocks and can
also retain editable designs, transforms, notes, hoop settings and
artwork. The [mySewnet save format](https://softwarehelp.mysewnet.com/MSM/100/Embroidery/Topics/Save.htm)
preserves multipart designs. The authoring profiles below cover
structural replay and edits to checked version-1 files.

## Framing and file records

Every multibyte field is little-endian. A chunk contains a four-byte
tag, a u32 flags word, a u32 payload byte size and its payload.
The checked files use a zero flags word and immediate chunk boundaries.
Strings are a u16 byte count followed by that many UTF-8 bytes.

| Order | Record |
| --- | --- |
| 1 | ASCII `%Vp4%`, u32 version 1, then the 20-byte version profile identifier |
| 2 | `info` containing an `nttn` chunk, u32 stated stitch count, u32 flattened color-block count, u16 stated design count, and four i16 extents |
| 3 | Hoop presence byte and, when present, the `hoop` chunk |
| 4 | Background presence byte and, when present, the `bkgd` chunk |
| 5 | `sbds` containing a u16 design count and that many `sbdn` chunks |

The observed version profile identifier is
`4D 73 61 0A DF 74 29 3C 87 6B 44 2C 84 2F 00 3C 7C F7 E7 A0`.
Use the recorded identifier for the checked version or retain the
source header as supplied. The extents are X minimum, Y minimum,
X maximum and Y maximum in 0.1 mm, with Y increasing downward.
The six checked files' extents match the flattened needle points.
All five plain Premier+ files count ordinary and extended sew
records in the stitch count. The scaled design's 5006 stated
events equal 4976 sew records, 23 trims and 7 block starts. Keep
the source count convention, including a stored count on a
structural edit that leaves the event counts unchanged.

A present hoop uses byte `01`. The `hoop` payload contains the
hoop name, machine family string, one option byte and two u16
dimensions in 0.1 mm. A Designer Diamond deLuxe family sample
stores a nominal 170 × 100 mm hoop as `1000, 1700` with option
0. The Designer Epic 2 sample stores `400, 400` with option 1.
Keep the dimension order and option when replaying an original.

A background uses byte `01` and a `bkgd` chunk with bytes `00 01`,
a u32 PNG byte count, the complete PNG and 24 further bytes.
Keep the 24 bytes from the source on image replacement.
An absent background contributes a single `00` and no chunk.
All six checked plain and transformed native examples write that
byte before `sbds`. The repository reader expects `sbds`
immediately after the last present optional chunk, so it needs
to consume this native absent-background byte. The accepted
single-design reader fixture uses the present-background layout.

An `nttn` chunk has a u16 entry count, with a four-byte tag
and a string for each entry. `ntes` is the note and `stgs`
is the settings text. Empty strings are valid. Keep entry order,
preserve unknown entries, and update the containing chunk
lengths for any change in text byte count.

## Design chunks and transforms

An `sbdn` contains a 17-byte prefix, an `nttn` chunk, a u8
child count, that many `trns` chunks, and a u32 color-block count.
The checked top-level and nested design prefixes are zero.
Keep the source prefix. The flattened color blocks follow:

| Field | Encoding |
| --- | --- |
| Current needle position at block start | i16 X, i16 Y in 0.1 mm |
| `thrd` chunk | Brand, catalog number and description strings, then two bytes for type and weight, RGB bytes and the two-byte trailer |
| Stitch length | u32 byte count |
| Stitch records | Exactly that many bytes |

The checked thread descriptors all use type `08`, weight
`28` and trailer `00 00`. Store the style fields and supplied
string values separately. Update both the editable child and the
corresponding flattened thread definition when replacing the
thread metadata in a matched child/parent pair.

A `trns` payload starts with one nested `sbdn` including its
chunk header, then the following 23-byte transform record.

| Offset after nested chunk | Type | Field |
| --- | --- | --- |
| 0 | float32 | X scale |
| 4 | float32 | Y scale |
| 8 | i16 | Zero in the checked transforms |
| 10 | float32 | X translation in 0.1 mm |
| 14 | float32 | Y translation in 0.1 mm |
| 18 | 5 bytes | Zero in the checked transforms |

With unit scales and field 8 equal to zero, the flattened
blocks copy their matching child's stitch stream byte for byte
and offset each absolute start by X and Y translation. All 49
blocks from five native files satisfy that rule. A separate
native sample has scales 0.456196785 and 0.492107809, with
translations about −0.00140381 and −0.746033. Its seven editable
and flattened blocks carry the same thread order, 4976 sew
records and 23 trims. The flattened positions and record
widths reflect scaling and quantization. Preserve those
flattened records when the transform itself is unchanged.
The source scaled geometry quantization, rotation field and
other transforms need separate evidence.

For an integer translation of an already flattened design,
update the two translation fields in the matched `trns`,
each parent block's absolute start and the corresponding
`info` extents. Keep child-local data and every relative
stitch record. Update `info`, `sbds`, `sbdn`, `trns`, `thrd`
and `nttn` lengths where child contents change. Keep the
cached flattened blocks alongside the nested design. Render
from the flattened blocks to avoid sewing both copies.

## Stitch bytes

| Bytes | Meaning |
| --- | --- |
| `dx dy` (dx not `0x80`) | stitch by signed bytes in 0.1 mm; Y points down |
| `80 01 dx16 dy16` | long stitch by signed 16-bit values (no closing `80 02`, unlike VP3) |
| `80 00 string` | stop with a message for the operator ("Put down the applique fabric") |
| `80 02` | no effect |
| `80 03` | trim |
| `80 04 chunk` | an `aplq` chunk (applique outline in float32 points), skipped |

The same design's VP3 has the same bytes, with big-endian long stitches followed by `80 02` and a
bare `80 00` where VP4 carries the message.

## Authoring vectors

- Five files from [the EmbroidePy sample corpus](https://github.com/EmbroidePy/samples)
  and the [PRONOM VP4 original](https://github.com/thorsted/PRONOM_Research/blob/1da3769e7a1c3596b0746edbaa9e67a271b8fd28/Submissions/Complete/Husqvarna%20Viking%20Embroidery/Samples/Embroidery.vp4)
  reserialize byte for byte, including the absent-background byte
  and nested designs. The PRONOM [VP3 sibling](https://github.com/thorsted/PRONOM_Research/blob/1da3769e7a1c3596b0746edbaa9e67a271b8fd28/Submissions/Complete/Husqvarna%20Viking%20Embroidery/Samples/Embroidery.vp3)
  has the same extents, thread RGB and order. The VP3 has fewer
  sew points than the editable VP4, with 4077 of 4081 sew points
  retained in the same order within their blocks.
- Add `(-17,29)` to the transform translation and parent block
  starts. Use note `Format probe — café` and first thread
  description `Édition thread` in the matching records. The
  six rewrites retain every relative record, reproduce the
  translated needle positions exactly and preserve the UTF-8
  values. The native prefix and nested transforms reserialize
  with their resized chunk lengths.
- A two-design vector uses the 16-block
  `spiralbox-premier.vp4` design twice, with the second design
  translated by `(180,240)`. Write both design counts as 2, the
  flattened block count as 32 and the stated count as 190.
  The checked reader recovers 32 blocks and all 190 needle
  positions in file order.
- A separate present-background vector wraps a 17 × 11 RGBA
  PNG. For pixel `(x,y)`, write `(13*x, 21*y, 7*(x+y), a)`,
  where alpha is zero when `(x+y) mod 3 = 0` and 255 otherwise.
  The reader returns the exact PNG. The vector uses zero in
  the final 24 bytes of the `bkgd` chunk.

For the absent-background vectors, the unchanged reader can
check the stitch list after the presence byte is consumed.
Multi-design native editor acceptance, exact scale and
rotation quantization, detailed appliqué and background
placement fields, and other versions need more evidence.

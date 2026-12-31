# Data Stitch STX

STX wraps an expanded EXP stitch stream with preview and style
data. The authoring layouts below cover `STX1.00` and `STX1.10`.
[Embird format list](https://www.embird.net/machine-embroidery-formats/index.htm).

## Header and sections

The file starts with a 48-byte little-endian header. Offsets
are absolute from the beginning of the file. The section length
is the distance to the next recorded offset.

| Offset | Type | Field |
| ---: | --- | --- |
| 0 | 8 bytes | ASCII `STX1.00` or `STX1.10`, then NUL. |
| 8 | u32 | Preview start, 48 in the checked originals. |
| 12 | u32 | Palette start. |
| 16 | u32 | Needle table start. |
| 20 | u32 | Stitch start. The stream extends to EOF. |
| 24 | u32 | Summary start. Zero when no separate summary exists. |
| 28 | u32 | Zero in the checked originals. |
| 32 | u32 | Producer count, zero in 1.00. The two 1.10 files store 3,495 and 1,492, equal to their paired FXY export counts. |
| 36 | u32 | Zero in the checked originals. |
| 40 | four i16 | In 1.10, negative of minimum decoded X, negative of maximum decoded X, maximum decoded Y, and minimum decoded Y in 0.1 mm. All zero in the six 1.00 files. |

| Section | 1.00 | 1.10 |
| --- | --- | --- |
| Preview | 314 zero bytes. | A complete 128 × 96 indexed GIF87a. Originals use 212 bytes. |
| Palette | 16 consecutive three-byte RGB values. | Same layout. |
| Needle table | 100 u16 big-endian entries. | Same layout. |
| Summary | Absent. | 40 bytes after the needle table. |
| Stitch stream | Begins at 610 in the originals. | Begins at 548 in the originals. |

Palette components in both profiles range from 0 to 63.
For a corresponding 8-bit RGB preview palette, scale each component
by 255/63 and round to the nearest byte. The original GIF has
its own color table. Preserve both palettes independently unless the
edit explicitly sets them together.

The 1.10 summary has right-justified, space-padded ASCII width at
offset 5, height at 13, and producer count at 20, each five bytes.
Tildes fill offsets 0–4, 10–12, 18, and 25–37. Bytes 38–39
are `0D 0A`. Keep the count in this summary consistent with the header.
The 1.10 count includes more entries than the local EXP stream.
A preview or palette edit can preserve the original count. For a
template rewrite with added sew records, increase both counts by
the added number while retaining the source convention.

For a different GIF length, keep the 48-byte header and relocate
the palette, needle table, optional summary and stitch stream by
the change in GIF byte length. Write all four affected offsets.
In the 1.00 profile keep the blank preview slot and zero summary
offset. Keep the table values and zero fields for a geometry-only
or preview-only replacement.

## Stitch stream

An ordinary record is signed X and signed wire Y, with displayed
Y equal to negative wire Y. The position starts at the origin and
uses relative displacements in 0.1 mm. `80` introduces a four-byte
command. The checked files contain `80 04 dx dy` for movement without
sewing, `80 01 00 00` for a color change, and `80 80 07 00`
for a trim. Preserve the two trim operand bytes. The two readers
consume them without changing motion. End the stream at EOF.
The records are the standard EXP geometry profile when read from
the stored offset. The stitch readers leave the preview and style
tables unread.

## Authoring vectors

- The six 1.00 originals and two 1.10 originals reserialize
  byte for byte. The source sets are the
  [EmbroidePy samples](https://github.com/EmbroidePy/samples) and
  [Embroidermodder sample corpus](https://github.com/Embroidermodder/website/tree/main/manual/samples).
- In all eight templates, change palette slot 2, using zero-based
  indexing, to six-bit RGB `3F 04 17`. Append ordinary sew bytes
  `01 01 FF FF` at EOF. They add the current point plus (1,-1)
  and return to the original endpoint. Increase both 1.10 count
  fields by two. Keep all existing relative records. Pyembroidery
  and the managed reader return identical command lists, including
  the two new sew positions.
- In the two 1.10 templates, also replace the 212-byte GIF with a
  128 × 96 GIF whose palette is derived from the edited RGB table.
  Set index at (x,y) to `(floor(x/8) + floor(y/8)) mod 16`.
  The checked GIFs have 1,900 bytes. The palette, table, summary
  and stitch offsets become 1,948, 1,996, 2,196 and 2,236.
  Pillow recovers all 12,288 indices from each relocated preview
  and both stitch readers recover the full rewritten sequence.

Other producer count conventions, exact needle-table semantics,
additional metadata and native application acceptance need more
evidence.

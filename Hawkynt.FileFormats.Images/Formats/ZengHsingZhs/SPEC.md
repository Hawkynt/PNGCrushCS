# Zeng Hsing ZHS

The checked `HSING11` profile stores a counted stitch stream, a thread
table with UTF-8 descriptions, and a 24-bit BMP preview.
[Embird format list](https://www.embird.net/machine-embroidery-formats/index.htm).

## Header and metadata

Offsets are absolute. Header integers are little-endian. The
first section after the header begins at byte 134 in both files.
Preserve unclassified bytes from the template.

| Offset | Type | Field |
| ---: | --- | --- |
| 0 | 7 bytes | ASCII `HSING11`. |
| 7 | u32 | Number of ordinary triples, including the end record and excluding checksum triples. |
| 11 | u32 | Sew record count. |
| 15 | u32 | Start of the stitch stream. |
| 19 | u32 | Start of the thread table. |
| 23 | u32 | Start of the preview record. |
| 28, 30, 34, 36 | i16 | Cached producer geometry. Its placement and orientation differ from the decoded geometry in the checked files. Preserve it for shape-preserving edits. |
| 104 | u32 | Same sew record count as offset 11. |
| 116 | u32 | Start of the thread description text, after its length word. |

At the thread-table offset, write a u8 count and that many RGB
triples in channel order. Then write a u16 byte count and that
many UTF-8 bytes. The two originals each use one thread entry.
An entry starts with `&$`, followed by chart, description and
catalog text separated by `&#`. The catalog value in the final
entry ends with `&%`, a two-character trailer. Retain the trailer
when replacing text. A single thread with empty fields is
`&$&#&#&%`. The recorded text length excludes the length word.

The preview record follows the text immediately. It consists of a
zero byte, a u32 BMP byte length and the complete BMP including
its file header. Both originals have a 75 × 55, 24-bit uncompressed
BMP with 12,594 bytes. The stitch stream follows the BMP.
Recompute the thread-text, preview and stitch offsets from the
serialized sizes. Preserve the cached geometry and opaque header
bytes when the path's extents are unchanged.

## Packed moves

Except for checksum records, a record consists of control,
packed byte A and packed byte B. Extract the raw axis bytes as
follows.

```text
rawX = (A & 55h) | (B & AAh)
rawY = (B & 55h) | (A & AAh)
```

Interpret each as signed two's-complement. Add one to values at
least 63 and subtract one from values at most -63. The cursor
starts at (0,0) in 0.1 mm units, with displayed Y the negative
of the packed Y. To encode, reverse the displayed Y sign first.
Map values at least 64 down by one and values at most -64 up
by one before weaving the bits. A single record can carry raw
decoded values -129 to 128 per packed axis, except -63 and 63.
These are encoding limits. Native physical motion limits need
separate evidence.

| Control | Effect |
| --- | --- |
| `02` | Sew the accumulated displacement. |
| `01` | Move without sewing. |
| `04` | The two current readers emit a stationary color change and discard accumulated motion. This control is not present in the two originals. |
| `80` | End. Both originals write `80 00 00`. |
| `10` | Arithmetic block sum, using the next two bytes as one u16. |

The readers accumulate packed displacement on controls they do not
recognize, including `41`, until they reach a movement or other
recognized operation. The native examples here use only `01` and
`02` for motion.

## Block sums

Group the ordinary triples into consecutive groups of 84, counting
the terminal triple in its group. After each full group write
`10` and a little-endian u16 sum of all 252 bytes in the group,
including the control bytes. Restart the sum for the next group.
After the final end record, write the same checksum triple for
the remaining partial group. A checksum triple contributes
neither motion nor a count and takes no part in the next sum.
All possible sums of 84 triples fit the u16 field.

The Embroidermodder export has 41 full groups and a final group of
36 triples. The Shamrockin export has 17 full groups and a final
group of 50 triples. The trailer sum includes the end control
byte. The two existing stitch readers skip interior sums and end
before consuming the last one. Check the sum in the serialized
data when verifying new output.

## Authoring vectors

- The two [Embroidermodder ZHS samples](https://github.com/Embroidermodder/website/tree/main/manual/samples)
  reserialize byte for byte. All 60 block sums and 4,958 ordinary
  records agree with their stored values.
- Keep one thread, change its RGB to `12 34 56` and its text to
  `&$Probe Chart&#Édition&#A042&%`. The preview record moves
  from 148 to 171, and the stitch stream moves from 12,747 to
  12,770 when retaining the BMP byte length. Set preview pixel
  (x,y) to RGB `(3*x, 4*y, (x+y) mod 256)`. The BMP reader
  recovers all 4,125 pixels in both replacement previews.
- Add sew displacements (7,-9) and (-7,9) before the end
  triple, leaving the endpoint unchanged. Increment the ordinary
  record count and both sew counts by two. Rebuild the checksum
  groups including the final one. Pyembroidery and the managed
  reader recover identical thread fields, color and stitch
  sequences on both rewrites.

Native acceptance, other thread counts, interpreted cached geometry
and additional machine commands need more evidence.

# Janome SEW

Issue #1099. SEW contains a fixed 7544-byte header with a thread palette
and optional monochrome graphics, followed by relative stitch records.
Existing files can supply their original header fields and preview
rasters for an exact structural rewrite. Use the corresponding count
convention when changing a file's stitch records.

## Header profiles

All numeric fields outside the bitmap pixels are little-endian.

| Offset | Size | Field |
| ---: | ---: | --- |
| `0x0000` | 2 | Thread-block count N, including the first thread |
| `0x0002` | 2 × N | Indices into the Janome SEW thread chart, in sewing order |
| `0x001A` | 24 | Twelve auxiliary u16 fields in the preview-bearing header. Keep each field. |
| `0x0032` | 24 | Twelve u16 per-block counts, with unused values generally zero |
| `0x004A` | 7470 | Optional graphics and padding, described below |
| `0x1D78` | Variable | Stitch stream |

Use the [79-entry SEW palette](SewThreadChart.cs), with entry zero meaning
unknown. Write ordinary thread indices 1–78. A structural round trip
preserves the original indices, even if a reader displays them modulo
79. The fixed preview header allocates space for twelve indices from
`0x0002` through `0x0019`. The original `spiralb0.sew` fixture declares
13 indices and uses the first auxiliary slot for index 13.
Preserve that layout on replay. A validated maximum for machine use
across output dialects remains open. PE-DESIGN writes 1 in every
auxiliary slot in its checked samples and Wilcom writes 8. The
`scene-me` and Premier files have values 7 or 0.

The per-block counts depend on the authoring producer:

| Profile | Value in a used count slot |
| --- | --- |
| Brother PE-DESIGN 11.50 and `Star.sew` | Number of 16-bit words in the block, including its closing color or end record. |
| Wilcom `random1-wilcom.sew` | Number of 16-bit words. Include the closing color command for every nonfinal block. Exclude the end command from the final count. |
| `random2-premier.sew` | Number of 16-bit words before the closing color or end command. |
| Naan Designs single-color exports | Logical records including end, counting an escaped jump once. |
| `scene-me.sew` and `spiralb0.sew` | Preserve the supplied values. A common counting rule is unverified. |

An ordinary stitch occupies one word. An escaped command with two
movement bytes occupies two words. A packed end marker `80 10`
occupies one word. Trailing zero padding does not enter the counts.

## Monochrome previews

The [KDE Janome format notes](https://community.kde.org/Projects/Liberty/File_Formats/Janome_Embroidery_Format#Bitmap)
describe the fixed slots. The verified files use these offsets even
with missing previews or differences between declared size and
capacity. Each slot begins with one byte of row stride in bytes and
one byte of height in rows. A present raster is row-major from the
top, leftmost pixel in bit 7, with set bits marking the foreground.
The slot capacity includes its two-byte header.

| Offset | Slots × capacity | Usual dimensions | Purpose |
| ---: | ---: | --- | --- |
| `0x004A` | 1 × 194 | 48 × 32 | Small whole-design image |
| `0x010C` | 12 × 68 | 24 × 22 | Small image for each thread block |
| `0x043C` | 1 × 386 | 64 × 48 | Larger whole-design image |
| `0x05BE` | 12 × 386 | 64 × 48 | Larger image for each thread block |
| `0x17D6` | 1 × 1442 | Variable | Outline and positioning graphic |

Use a zero-filled slot for a missing graphic in the verified optional
preview profile. Preserve all supplied bitmap bytes on reserialization,
including blank slots written with dimensions. Never let a slot's
raster extend into the next slot. Brother PE-DESIGN and the `Star.sew`
sample declare height 24 for the 68-byte per-block slots, which can
store only 22 rows at stride 3. Keep the literal dimension byte and
the bounded slot contents in those files. Canonical new 24-wide
previews can use the verified 22-row convention. The last slot has
1440 bytes available for rows. Observed sizes include 120 × 80,
104 × 90, 64 × 64 and 40 × 40. Retain the supplied outline when it is
required for the source dialect. The exact producer-specific rasterization
and hoop layout are still open.

## Stitch stream

An ordinary record contains signed bytes `dx, dy`, in units of 0.1 mm.
Positive file Y points up. X value `80` introduces an escape.

| Record | Meaning |
| --- | --- |
| `80 01 00 00` | Advance to the next thread. An odd control byte has this meaning in the reader, and its two argument bytes do not move the needle. |
| `80 02 dx dy`, `80 04 dx dy` | Travel by two signed deltas |
| `80 10` | End in the packed producer profiles. Naan and Wilcom usually end at that byte pair. PE-DESIGN and Star add sixteen zero bytes. Some older streams use EOF alone. |

Use movement components in −127 through 127 for new records. Split
longer travel into multiple records. The format has no dedicated
trim event in the checked profiles. The compatible writer uses a
jump sequence where a trim is required and a repeat of the thread
entry for a stop. A zero-motion sew remains a real record.

[OpenStitch's MIT or Apache-2.0 writer](https://github.com/cristianonescu/OpenStitch/blob/73a9604408278e70246085f719852bcd373ca21f/crates/openstitch-formats/src/sew.rs)
supports the compact header with zero-filled auxiliary and graphics
fields. For the PE-DESIGN stitch profile, the input design is centered
in needle-point bounds. The stream origin is 159 units left and 97
units above that center, as measured in the two published references.
PE-DESIGN begins with `80 02 00 00` and puts a zero-motion sew before
each color change. Keep those fields and the stream origin when
replaying that profile. Moving the 40 mm reference design on the
page produced identical output.

The repository reader and Pyembroidery 1.5.1 also read `80 10 dx dy`
as an escaped sew when the two argument bytes are available. For the
observed PE-DESIGN trailer this produces eight extra zero-motion sew
events. The compatible OpenStitch reader treats `80 10` as end. Strip
the known end padding when comparing stitch events across those
readers, and retain it on exact replay.

## Acceptance vectors

- The five existing repository originals recover the same stitches
  and threads as Pyembroidery 1.5.1. Three additional Naan exports
  demonstrate absent graphics and partial graphics. Four
  [PE-DESIGN references](https://github.com/cristianonescu/OpenStitch/tree/73a9604408278e70246085f719852bcd373ca21f/compat/reference/machine)
  establish the padded end, count table and other header conventions.
- Given threads 20 and 63, encode the sequence below at `0x1D78`.
  The expected sew positions in Y-down coordinates are `(141,107)`,
  `(14,72)`, `(14,72)` and `(-11,39)`. The two jumps finish at
  `(14,-20)` and `(-26,51)`. Pyembroidery returns those positions and
  the intervening color change both with a minimal header and with
  seven authored bitmap slots. Set a single pixel at `(w-1-i,h-1-i)`
  in bitmap slot i, in file order. Use both whole-design previews,
  the first two images in each per-block group, and the 120 × 80
  outline. All seven bit positions recover independently.
- The compatible OpenStitch writer produced fresh compact files for
  four original patterns with one to three colors, jumps, and split
  long movements. Each had a zero-filled header after the palette
  and a sixteen-byte padded end. Pyembroidery decoded the expected
  order of stitch, jump and color commands after removing that padding.
- For a count-table check, `machine-formats.sew` has 51 and 573 words
  in two blocks including the color and end commands.
  `sew-square-centre.sew` has 605 words in a single block.
  These counts exclude each file's sixteen-byte zero suffix.

```text
80 02 0E 14  7F 81  81 23  00 00  80 01 00 00
80 04 D8 15  0F 0C  80 10
```

The concrete compact and preview profiles cover the wire layout and
stitch rules. Native machine acceptance, all imaging presets and
the auxiliary table's complete semantics need additional evidence.

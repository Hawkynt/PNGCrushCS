# Brother PMV stitch pattern

Issue #1095. A PMV is a one-thread decorative sewing pattern for
My Custom Stitch. The repository has a reader and a stitch-level
writer. The published machine instructions specify a design area of
7 mm by 37 mm for the documented models. The wire encoding and the
limits of a particular machine are separate. [Brother My Custom Stitch manual](https://support.brother.com/g/s/hf/htmldoc/hsm/om/888p5x/en/05_06.html).

## Header and stitch blocks

The checked files have a 100-byte header. All integers wider than
one byte are little-endian.

| Offset | Size | Field |
| ---: | ---: | --- |
| `00` | 8 | ASCII `#PMV0001`. |
| `08` | 36 | Banner bytes. The pyembroidery profile uses ASCII dots. Machine captures described by EduTech Wiki carry a manufacturer notice. |
| `34` | 1 | Signed length table index adjustment. |
| `35` | 1 | Signed width table index adjustment. |
| `4A` | 2 | Signed left/right shift from the machine. Its physical units need a native comparison. |

Keep the other header data unchanged when editing a template. The
current readers skip the banner, table index adjustments and shift
when returning raw stitch coordinates. The metadata fields are
reported in the [EduTech Wiki PMV format analysis](https://edutechwiki.unige.ch/en/Stitch_format_PMV).

Each block has a u16 point count followed by a u16 byte count and
then two bytes per point. For new point blocks use a byte count of
twice the point count, below 256. The first point byte is a relative
step along the fabric feed axis. The second is an absolute offset
across the seam. The first point starts from X = 0. Accumulate X
across all blocks, and negate the seam offset for displayed Y.
Each coordinate unit is 0.25 mm.

For the repository writer, encode X values -31 to 32. Add 64 to
negative values. Encode seam offsets -15 to 16, adding 32 to the
negative values. The decoders subtract 64 from X bytes greater than
32 and subtract 32 from offsets greater than 16. Four sample files
have X bytes with the high bits set and therefore decode to larger
positive steps using that rule. A structural writer can preserve
those point bytes. Their native interpretation needs a matching
Brother export. The current stitch writer rejects out-of-range
points, non-sew events and patterns outside 1–100 points.

## Terminators and control tables

The compatible writer appends `00 00 00 01` after its point block.
This is the zero-point, 256-byte-count sentinel. Write the sixteen
bytes `00 00 00 00 05 00 00 00 00 00 00 00 00 00 02 00`, then
`00 01 00 00`, then the length and width tables. Each table has a
one-byte default entry index, a one-byte entry count and that many
pairs of u16 values. Append `12 00` and sixteen zero bytes after the
width table. Adjustments in the header select an index relative to
its table default. Preserve trailer and default indices when
repacking original profiles.

The compatible length table has these 18 entries and default 17.

```text
0,0       10,71     20,143    40,214    60,286    80,357
100,429   120,500   140,571   160,714   180,786   200,857
250,1000  300,1286  350,1429  400,1571  450,1786  500,2000
```

Let `width` be the difference between the largest and smallest seam
offsets in quarter millimetres. For a zero-width design write one
entry `(8192,1000)` with default zero. Otherwise write 15 entries
with index `i` from 0 to 14. The pair is `(50*i, round(2000*i/width))`.
The current compatible writer rounds to nearest with midpoint ties
resolved to even and uses default 14. The five archival examples use
the same pairs but choose the index whose second value equals 1000.
Their width ranges are 24, 26 or 28 and their length default is 12.
The length and width tables survive raw structural edits. On a new
geometry use the matching writer profile. The native table generation
rules for other models need further captures.

The four archival files `random1`, `random2`, `random3` and `scene`
end their point list with eight zero bytes, then `02 00 00 01 00 00`
before the tables. The current readers skip the two empty blocks and
stop at the `(2,256)` sentinel. In `spiralbox` the points are followed
directly by `00 01 00 00` and the tables. Both current readers interpret
this as a 256-point header and fail. A structural parser can identify
its short trailer by validating both table lengths and the exact suffix.
Inserting `00 00` before these four bytes creates a compatible
zero-count sentinel and restores all 100 points without changing
the tables.

## Verification

- All five archival PMV files replay byte for byte, including the
  short Spiralbox trailer and the high X bits in the other files.
  [EmbroidePy samples](https://github.com/EmbroidePy/samples).
- For each template split the points into blocks of 40 and 60, set
  header bytes `FE` and `03` for the table offsets and store `F9 FF`
  for the shift. Preserve the points and section data. The two
  readers agree on all five geometry projections after adding the
  missing sentinel prefix in the Spiralbox case. The changed
  metadata bytes remain available to a structural decoder.
- The current writer emitted all 32 representable width ranges
  from 0 to 31, with X steps +32 and -31. Both readers recovered
  the expected raw points. The emitted table defaults, entries,
  terminal records and padding matched the layout above. This
  verifies the managed writer and the independent execution of
  the MIT pyembroidery reader using its compatible projection.
  [Pyembroidery](https://github.com/EmbroidePy/pyembroidery).

Model-dependent dimensions, single/triple sewing semantics and
machine interpretations of header fields and high point bits require
native samples. [Brother Stitch Design Factory manual](https://support.brother.com/g/s/hf/htmldoc/ped/im/ped11/en/PED11_EN/pages/14_1180154.html).

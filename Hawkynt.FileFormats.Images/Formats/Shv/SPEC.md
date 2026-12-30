# Husqvarna Viking SHV embroidery

Issue #1098. SHV stores one stitch design with its own name, indexed
preview, and ordered thread blocks. A complete Designer I disk or
USB layout also uses the menu and display files described in
[Viking's Disk Manager FAQ](https://www.vsmsoftware.net/FAQ/3D/HusqvarnaViking/HV_3D_FAQ.pdf#page=48).
Preserve those files when replaying a complete disk.

## File layout

All multi-byte values are big-endian.

| Location | Value |
| --- | --- |
| 0 | 86-byte producer banner |
| 86 | u8 name length followed by that many name bytes |
| After the name | u8 width, u8 height, then four preview parameters |
| After the preview parameters | `width × ceil(height / 2)` bytes of indexed preview |
| After the preview | u8 thread-block count N |
| After N | 18-byte summary |
| After the summary | N × 14-byte thread-block descriptors |
| Block table end or two bytes before it | Stitch stream of the described block word counts |

PE-DESIGN and the archived Designer I disk file use the exact banner
`Embroidery disk created using software licensed from Viking Sewing Machines AB, Sweden`.
Two other originals begin `This is an SHV format embroidery file`
(Wilcom) or `This Design was created with the Wings` (Wings). Keep the
complete 86-byte banner and original name bytes on a rewrite. A new
PE-DESIGN-style file uses a UTF-8 name with the byte length in the u8
field. Typically that name is the exported filename stem.

## Indexed preview

Each byte carries two 4-bit pixel indices. Write columns from left
to right. Within a column, write rows from bottom to top, first in
the high nibble and then in the low nibble. A column's final low
nibble is padding when the height is odd. Preserve the existing
padding nibble on a byte-for-byte replay.

PE-DESIGN writes the integer halves of width and height in the next
two bytes, then repeats the pair. For the sub-253-mm native references
the image dimension for an extent E in 0.1 mm is
`2 * floor((E + 10) / 20) + 2`. This yields a 62-pixel preview for
59.0, 59.5 and 60.0 mm widths. The archived Designer I file uses
143 × 160 pixels and the four bytes `47 50 62 7C`. The Wings
37 × 37 file uses `13 13 13 13`. Keep the original preview
parameters in those dialects.

PE-DESIGN has a separate preview palette. Clear pixels use zero.
The other measured entries map from the SHV thread chart as follows.

| Chart indices | Preview index |
| --- | ---: |
| 0, 38 | 1 |
| 33 | 3 |
| 36 | 8 |
| 5 | 9 |
| 6, 22 | 10 |
| 41 | 11 |
| 25, 37 | 12 |
| 10, 42 | 13 |

The [OpenStitch writer](https://github.com/cristianonescu/OpenStitch/blob/73a9604408278e70246085f719852bcd373ca21f/crates/openstitch-formats/src/shv.rs)
(MIT or Apache-2.0) uses the nearest measured palette color for the
remaining entries and draws an approximate preview from the
needle points. PE-DESIGN's exact preview rasterization and the other
native preview palettes still need evidence. The indexed raster
layout supports exact replay independently of the rasterization.

## Summary and thread blocks

After the color count, the checked PE-DESIGN and Wilcom files
contain `C4 28 00 30 00 00`, four i16 bounds, then the u32 total
number of two-byte words in the stream. The Designer I file starts
with `C4 28 00 90 00 00`. Store the bound order X maximum,
Y maximum, X minimum, Y minimum. PE-DESIGN records Y-down bounds.
Wilcom and the archived Designer I file report the Y limits in
the opposite direction. The Wings sample's saved summary does
not match either needle-point bound convention or the total word
count. Retain its summary as producer data.

Each 14-byte block descriptor contains the u32 word count of that
block, a u8 index into the 43-entry SHV thread chart, five auxiliary
bytes, and two i16 starting coordinates X and Y. PE-DESIGN and
Wilcom use five zero bytes. The archived Designer I file contains
nonzero values, including `04 00 00 25 27` in its first block.
In all eleven table-end samples the start coordinates are Y-down
and match the endpoint of the preceding block, with `(0,0)` in
the first. Keep the opaque auxiliary bytes and starts when editing
a template. Fresh PE-DESIGN-style records use the calculated starts
and zero auxiliary bytes.

PE-DESIGN, Wilcom and the Designer I archive place all counted
words immediately after the descriptor table. The Wings fixture
places one word in the final two bytes reached by the table walk,
so exactly one fewer word follows the table. Use the actual file
extent and the sum of the declared block word counts to select the
observed layout. A rewrite that changes its final table bytes must
preserve the first stitch word in that shared position.

## Stitch records

Use relative displacements in 0.1 mm, with X rightward and file Y
downward. An ordinary two-byte record is signed X followed by
signed Y. It sews in normal mode and travels in jump mode.

| Control | Words | Arguments and effect |
| --- | ---: | --- |
| `80 01` | 3 | Big-endian i16 X and Y displacements. Move and enter jump mode. |
| `80 02` | 1 | Leave jump mode. In PE-DESIGN's native profile, an implicit needle point is placed at the landing coordinate. |
| `80 03` | 1 | Marker without displacement. PE-DESIGN places it before long moves. |

Use −127 through 127 for short deltas to avoid the escape byte
in X. Use the signed 16-bit range for a single long displacement.
PE-DESIGN emits `80 01 dx dy 80 02` for a frame move to its next
needle position, including a long stitch that exceeds the short
range. A PE-DESIGN-compatible encoder can use 380 units on either
axis for the long-move marker threshold. The native samples
bound the exact threshold between the largest unmarked move of
367 units and the smallest marked move of 387. Wilcom can emit
larger moves without the marker. In the archived Designer I file
22 `80 03` markers occur, including two at the end of the last block.

Color changes derive from consumption of the per-block word counts.
There is no separate color opcode or file-end record in the
checked files. The total is the sum of every opcode and argument
word, including marker words. Keep one block per thread run; a
same-thread repeated block can represent a stop as in the
compatible writer. The u8 block count caps that representation
at 255 blocks, subject to the target machine's own limits.

The repository reader and Pyembroidery 1.5.1 use the two-byte
overlap and read `80 02` as a mode change without an implicit
needle drop. In a table-end file this adds an initial short sew
from the table and an extra color transition at the last block.
Use the table-end position and landing behavior when checking
PE-DESIGN geometry.

## Acceptance vectors

- Eight [PE-DESIGN 11.50 exports](https://github.com/cristianonescu/OpenStitch/tree/73a9604408278e70246085f719852bcd373ca21f/crates/openstitch-formats/tests/fixtures/pe11)
  reproduce byte for byte with their original preview pixels.
  `sample-basic.shv` has 281 and 198 words in its two blocks.
  `pe-c17.SHV` has 17 blocks and 1818 words.
  The compatible OpenStitch writer passes the source's native-reference
  tests for the table-end framing, needle paths, marker behavior
  and preview dimensions.
- The two Wilcom fixtures both use the table-end position.
  `spiralbox-wilcom.SHV` has 139 words. The Wings counterpart has
  144 words starting two bytes before the table end. Both replay
  exactly with their original producer fields.
- The [archived Designer I disk design](https://github.com/thorsted/PRONOM_Research/blob/1da3769e7a1c3596b0746edbaa9e67a271b8fd28/Submissions/Complete/Husqvarna%20Viking%20Embroidery/Samples/DES01_01.SHV)
  has seven blocks, 6241 words and 503 long moves. Its original
  stream and indexed preview replay exactly. Replacing the eight
  name bytes with `SHV Test` and the first preview byte with
  `C4` preserves every decoded stitch and chart color in
  Pyembroidery. The edited preview byte gives indices 12 and 4
  to the bottom two pixels in the leftmost column.

Native machine write acceptance, the full Designer I companion
file layouts, and producer-specific graphics and auxiliary fields
remain open.

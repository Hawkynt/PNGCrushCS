# Brother PHB embroidery

Issue #1095. The verified `#PHB0003` profile stores a fixed label,
thread indices, previews and one PEC stream with enclosing length
fields. The layout below reproduces the repository's `Star.phb`
fixture from Embroidermodder and supports edits to its label and
equivalent PEC encodings.

## Container layout

All multi-byte size fields are little-endian.

| Offset | Field in the checked version |
| --- | --- |
| 0 | Eight-byte `#PHB0003` signature |
| 8 | ASCII `LA:`, then a space-padded label through offset `0x4F` |
| `0x50` | u32 total file byte size |
| `0x54` | u32 relative value added to `0x52` to locate the first descriptor |
| `0x6C` | u16 preview width, 48 |
| `0x6E` | u16 preview height, 38 |
| `0x70` | u8 preview stride, 6 |
| `0x71` | u16 count followed by that many Brother PEC chart indices |
| After the chart indices | PEC-style monochrome preview bytes and other producer data |

In `Star.phb` the width, height and stride give 228 bytes per
preview. The preview region through the first descriptor also has
producer bytes. Preserve this complete region on a stitch-only rewrite.

Let A be `0x52 + u32[0x54]`. The first descriptor has a u32 length
at A and a u32 tail size at A + 4. In the checked version the second
descriptor starts at B = `A + u32[A] + 2`. The second descriptor
has a u32 length at B and a u32 tail size at B + 4. Its length
locates the PEC header at C = `B + u32[B]`. The u32 tail sizes
are the total file byte length minus A or B, respectively.
Keep all other descriptor fields when rewriting the stitch stream
without changing its design envelope.

At C + 14 is the secondary color byte N. After N and its N palette
bytes, at C + 15 + N, is a u24 PEC length. It counts bytes from
immediately after the u24 through the byte before the `FF`
stitch terminator. In `Star.phb` the first movement begins 21
bytes after the beginning of the u24. That interval contains
producer fields, an `F0` dimension header, and the two
additional 16-bit values before the stitch stream. Retain those
values and the secondary palette in a template rewrite.

When the PEC stream grows or shrinks without changing the
design bounds, adjust the u24 PEC length, both u32 descriptor tail
sizes and the u32 file size. Keep the offsets to unchanged sections.
In the verified fixture the final single byte `FF` terminates
the file.

## PEC stitch stream

PEC uses relative X and Y in 0.1 mm. An axis can be a signed 7-bit
short value or a signed 12-bit long value. The long form has high
bit set. Bit `10` in its first byte marks travel and bit `20`
marks trim. `FE B0 xx` advances the color block. Use the enclosing
length and keep the original end form, including `FF 00` where
present. Consecutive identical thread indices can represent a
stop. The repository and Pyembroidery preserve the ordered
Brother chart indices when reading these blocks.

## Acceptance vector

In `Star.phb`, A, B and C are 583, 628 and 726. The PEC length
field is at 743, the movement stream starts at 764, and the last
byte at 5849 is `FF`. Replace the first `00 00` zero-motion
stitch with `80 00 80 00`, put `Test` in place of the four
label letters, and increment the four enclosing lengths by two.
The compatible Pyembroidery 1.5.1 reader recovers all 2542
stitch commands and both original colors exactly.

The supported fresh-write profile starts from a known
`#PHB0003` template. New preview generation, independent machine
acceptance, changes to program bounds, and other revisions remain
open. See the [Brother PHC sibling format](../Phc/SPEC.md) for the
different NV800E group and section framing.

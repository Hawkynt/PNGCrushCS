# SPX machine stitches

SPX is a relative stitch motif format. The authoring profile below
covers the two original `%spx%` files published by Embroidermodder.
[mySewnet's SPX import](https://softwarehelp.mysewnet.com/MSW/100/DrawPaint/Topics/Insert_Machine_Stitch.htm).

## Block framing

The five ASCII bytes `%spx%` introduce an outer block of type 1.
Each block contains its one-byte type, two bytes `01 01`, a
big-endian u32 payload byte length and the payload. The size excludes
the seven-byte block header. The two files have the following tree.

| Block | Payload |
| --- | --- |
| 1 | Big-endian u16 name byte length, that many UTF-16BE bytes, then one block 7. Both names are 39 spaces, stored in 78 bytes. |
| 7 | Bytes `00 01`, block 6, byte `01`, block 5, byte `01`, and block 3. Preserve the observed prefixes and counts. |
| 6 | 109 bytes of design settings, including cached dimensions. |
| 5 | 30 bytes of design settings, including cached dimensions. |
| 3 | 16 bytes of design settings, followed by block 2. |
| 2 | Nine-byte stitch records through the end of the block. The final record also ends the file in both samples. |

In this 78-byte name profile, block headers begin at file offsets
5, 92, 101, 218, 256 and 279, in tree order. Records begin at 286
(`11E`). The two readers in common use start at this fixed offset.
For these authoring profiles keep the UTF-16BE field at 39 code
units, including padding. Recompute the lengths of blocks 2, 3,
7 and 1 when the stitch count changes.

## Geometry and metadata

Each nine-byte record in both files begins `80 2F` and ends
`80 0F`. Between those words are i16 Y, i16 X and an i8 Y
adjustment. Both i16 values are big-endian. The cursor starts
at (0,0). Add the stored X to X. Subtract the sum of the
stored Y and signed adjustment from displayed Y. The record
advances and sews the new position. The originals use signed
adjustments of -10, 0 and 10. Preserve them on replay or subtract
the selected adjustment from the negated wanted displacement to
encode a new Y word. The counted block has no separate terminal
record. Zero-distance records occur at the end of both originals.

Width and height are differences between the largest and smallest
decoded coordinates on each axis. The decoded coordinate unit
matches 0.1 mm in the paired DST files after translating the origin.
Store the following u32 big-endian values, relative to each block's
payload. Keep the other bytes in blocks 6, 5 and 3 from the template.

| Block | Offset | Value |
| --- | ---: | --- |
| 6 | 31 | Width × 100 |
| 6 | 35 | Width × 200 |
| 6 | 72 | Height × 100 |
| 5 | 17 | Width × 100 |
| 5 | 21 | Height × 100 |

The original `Embroidermodder.spx` has 3,472 records and spans
2,225 by 514 coordinate units. The original `shamrockin.spx`
has 1,475 records and spans 499 by 493 units.

## Verification

- The two [Embroidermodder sample sets](https://github.com/Embroidermodder/website/tree/main/manual/samples)
  reserialize byte for byte. Offset the SPX origin by the first
  sew point of each paired DST. This reproduces 3,406 of
  3,407 Embroidermodder and 1,471 of 1,473 Shamrockin DST sew
  positions, in order. The SPX paths contain extra short steps
  and stationary tail records.
- Set the name to `Édition 32` and pad to 39 UTF-16BE code units.
  From the original last position, add a sew point at
  (original maximum X + 7, original maximum Y + 9), then return
  to the last original point. Use signed adjustments -10 and 10
  respectively for the two records. Increment each enclosing byte
  length by 18 and recompute all five dimension words. Both
  pyembroidery and the managed reader recover all 3,474 and
  1,477 sew positions. The regenerated block lengths and edited
  name also read back exactly from the wire.

Other header options, record flags, variable names and native
editor or machine acceptance need more evidence.

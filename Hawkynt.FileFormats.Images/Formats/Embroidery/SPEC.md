# Minor embroidery machine formats

The stitch-list formats in the folders named below share one model, `EmbroideryPattern` in this
folder (the package's shared `EmbroideryStitch`/`EmbroideryThread` list with a label): absolute positions in 0.1 mm, Y pointing down, commands numbered as pyembroidery numbers
them (STITCH 0, JUMP 1, TRIM 2, STOP 3, END 4, COLOR_CHANGE 5, SEQUIN_MODE 6, SEQUIN_EJECT 7,
NEEDLE_SET 9). Every reader is a conversion of the pyembroidery 1.5.1 reader of the same name
(MIT, rung 1; see `THIRD-PARTY-NOTICE.pyembroidery.txt`) and reads the stitch list pyembroidery
reads from the same bytes, apart from the two deviations marked below. Readers stop at the first
record they cannot classify, as pyembroidery does, and refuse a file that sews nothing.

Drawing: `EmbroideryCanvas` with `EmbroideryRendering.StopAsColorBlock`: one-pixel lines on white
for every sewn move. COLOR_CHANGE and STOP move to the next thread; NEEDLE_SET n selects thread n
(1-based) of the file's list. A file without colours is drawn from the Brother chart, as DST is.
The canvas is the stitch extent together with the start point.

## Layouts

Signed means two's complement; "sign flags" means unsigned magnitudes whose signs the control
byte carries. pyembroidery's Y is the negated file Y.

| Format (folder) | Ext. | Header | Record | Notes |
|---|---|---|---|---|
| Toyota 10o (`Toyota10o`) | .10o | none | 3: ctrl, \|y\|, \|x\| | ctrl&0x20 x<0, &0x40 y<0; low5 0 stitch, 0x10 jump; 0x8A start, 0x85 colour, 0x82 stop, 0x81 trim, 0x87 end. The `.00o` sidecar is not needed. |
| Toyota 100 (`Toyota100`) | .100 .101 | none | 4: ctrl, ?, x, y | magnitude > 0x80 is negative (x-0x80); ctrl 0x61 stitch, odd jump, else colour change. |
| Bits & Volts BRO (`BitsVoltsBro`) | .bro | 0x100, `55 01 00` name | 2: signed x, y | `80 ??` then control: 00 skip, 02/E0 end, 7E/03 jump (int16 x, y), E1–EF needle n-0xE0 + jump. |
| Elna EMD (`ElnaEmd`) | .emd | 0x30, `JEMD0` | 2: signed x, y | `80` then: 80 jump (2 more bytes), 2A colour, 7D skip, AD/90 trim, FD end. |
| Eltac EXY (`EltacExy`) | .exy .e00–.e02 | 0x100, 128 × `0` | 3: DST | DST record decoding and trim recovery (three jumps). |
| Fortron FXY (`FortronFxy`) | .fxy .f00–.f02 | 0x100, as EXY | 3: Z | Z records, below. |
| Gold Thread GT (`ZskDsz`) | .gt | 0x200, DST text | 3: Z | byte for byte the DSZ layout; read by the DSZ reader. |
| Inbro INB (`InbroInb`) | .inb | 0x2000, name | 3: \|x\|, \|y\|, ctrl | ctrl&0x40 x<0, &0x20 y<0; low4 0 stitch, 1 colour change with move, 2 jump; else end. |
| Mitsubishi MIT (`MitsubishiMit`) | .mit | none | 2: x, y | 5-bit magnitude in 0.2 mm, sign bit 7, ctrl = (b0 bits 5–6) << 2 \| (b1 bits 5–6): 1100 jump, 1000 colour change after a 0111, 0000 end (reading continues), else stitch. |
| Ameco NEW (`AmecoNew`) | .new | 2: count | 3: \|x\|, \|y\|, ctrl | &0x40 x<0, &0x20 y<0; low5 0 stitch, 0x11 end, bit 1 colour, bit 0 jump, else skipped. |
| Gunold STC (`GunoldStc`) | .stc | 0x28, `DESIGN:` | 3: signed x, y, ctrl | 1 stitch, 0 jump, 25 end, else needle ctrl-2. |
| Data Stitch STX (`DataStitchStx`) | .stx | `STX1.`; stitch offset uint32 at 0x14 | 2: EXP | Melco EXP records (`80` escapes: 80 trim, 02 stitch, 04 jump, 01 colour + optional jump), decoded by the EXP reader's lenient mode. |
| Happy TAP (`HappyTap`) | .tap | none | 3: DST | DST records from byte 0; Wilcom's start with all-zero records. |
| Zeng Hsing ZHS (`ZengHsingZhs`) | .zhs | `HSING11`; stitch offset 0x0F, thread offset 0x13 | 3: ctrl, b1, b2 | x = b1&0x55 \| b2&0xAA, y = b2&0x55 \| b1&0xAA, signed, ±63 and beyond widened by one; ctrl 10 checksum, 02 stitch, 01 jump, 04 colour, 80 end, others accumulate. Threads: count, 24-bit BE colours, uint16 length, text `&$chart&#description&#catalog..`. |
| Janome JPX (`JanomeJpx`) | .jpx | stitch offset uint32 at 0, colour count at 0x20, indices from 0x3C | 2: signed x, y | `80` then 2 bytes: 02 jump, 01 colour (+ jump only if x and y both non-zero), 10 end. Colours are Janome chart indices. |
| SPX (`SpxEmbroidery`) | .spx | 0x11E, `%spx%` | 9 | ?, ?, int16 BE y (negated), int16 BE x, int8 subtracted from y, ?, ?. Stitches only, no end. |
| Tajima TBF (`TajimaTbf`) | .tbf | 0x600: `3.00`, `LA:` at 0x80, needle order at 0x10A, `0x45 R G B 0x20` threads at 0x20E | 3: signed x, y, cmd | 80 stitch, 90 jump (0,0 is a trim), 81 needle (next entry of the order; 0 means stop), 40 stop, 86 trim, 8F end. |
| ZSK DSZ (`ZskDsz`) | .dsz | 0x200, DST text | 3: Z | Z record: \|y\|, \|x\|, ctrl; &0x40 x<0, &0x20 y<0; low5 0 stitch, 1 jump; 0x82 stop, 0x9B trim, 0x83–0x9A needle (ctrl-0x83)>>1. |
| ZSK DSB (`ZskDsb`) | .dsb | 0x200, DST text | 3: B | B record: ctrl, \|y\|, \|x\|; &0x40 y<0, &0x20 x<0; low5 0 stitch, 1 jump, 7 trim, 8 stop, 9–23 needle low5-8, 24 end. **Deviation 1**, below. |
| ZSK ZXY (`ZskZxy`) | .zxy .z00–.z02 | blocks `F0`, uint16 BE length, payload | 3: ctrl, \|x\|, \|y\| | &0x08 x<0, &0x04 y<0; ctrl&~0x0C 0 stitch, bit 1 jump, bit 5: x byte FF end else needle = y byte. **Deviation 2**, below. |

Detection: STC, STX, EMD, ZHS, SPX and TBF by their leading text; ZXY by `F0 01 CA 00 01`. DSZ and
DSB share DST's header, so the registry first finds DST from the first 64 bytes and then looks at
up to 64 KiB: when the first 32 records after the header do not all carry DST's two set bits and
fit exactly one of the Z and B encodings, the file is that one. TAP shares its extension with
Oric tapes and is chosen when the whole file is DST records ending in an end record. JPX shares
its extension with JPEG 2000, which has its own signature, and is chosen when its header offsets
fit the file. The rest are known by extension only.

## Deviations from pyembroidery

1. **DSB controls without sign bits.** pyembroidery compares the control byte whole (E7, E8,
   E9–F7, F8). The EmbroidePy `*-me.dsb` files write the same controls with the sign bits clear
   (0x89–0x8F, 0x98) and pyembroidery stops at the first of them, keeping 7–18 entries of about
   250. Read by the low five bits they draw what the DSZ of the same design draws (tested). A low
   five value of 2 occurs only in those files and is read as a jump: a hypothesis, the reading
   under which the files agree with their DSZ twins.
2. **ZXY thread blocks.** pyembroidery skips the first block only. Files from Wilcom and the "-me"
   producer add one block per needle, `F0 00 49 02 00 n R G B …`, which pyembroidery reads as
   stitches (designs up to five times too large). Every leading `F0` block is skipped here, which
   reads files without thread blocks exactly as pyembroidery does, and each needle's colour is
   taken from its block (equal to the TBF of the same design; tested).

## Writing

TBF and TAP have writers, the two formats an open implementation writes (pyembroidery's
`TbfWriter`, libembroidery's `writeTap`). A picture is digitized as for DST: one sewn segment per
same-colour run, one block per colour. TBF changes to needle n before the n-th block and lists
the colours as its threads; long moves are split into steps of at most 127. TAP is the DST
writer's record part, so it carries no colours. EXY, FXY, INB, ZHS, JPX and SPX currently have readers. The JPX authoring profile is specified below.

## Elna EMD authoring

A 48-byte little-endian header precedes the stitch stream. The Elna export
from [Naan Designs](https://www.naandesigns.com/sample) and the Wilcom
`spiralbox-wilcom.EMD` fixture have the same header structure.

| Offset | Type | Field |
| --- | --- | --- |
| 0 | 6 bytes | `4A 45 4D 44 30 00` (`JEMD0` and a NUL) |
| 6, 8 | u16 each | Values 101 and 10 in both exports |
| 10, 12 | u16 each | Width and height in 0.1 mm |
| 14 | u16 | Number of color blocks including the initial thread |
| 16 | u32 | Producer count, 1751 in Three Hearts and 125 in Spiralbox |
| 20 | 8 bytes | Zero in both exports |
| 28 | i16 | Value −24 in both exports |
| 30 | 18 bytes | Zero in both exports |

Both sample streams use the lower-left corner of the design as their
origin, with positive stored X to the right and positive stored Y upward.
Their header dimensions equal the decoded movement extents. Their
terminal positions differ. Three Hearts returns near the center with a
jump and a sew operation. Spiralbox ends at the lower-right corner after
a trim, three jumps and a zero-motion sew.

An ordinary record is two signed bytes, X then Y, in 0.1 mm. X value
`80` introduces a control. Use −127 through 127 on both axes for the
conservative fresh-write movement range. Split a longer travel at the same
destination without adding needle drops. Preserve explicit zero-motion
sew events.

| Bytes | Meaning |
| --- | --- |
| `80 7D` | Two-byte setup record, written first in both original exports, without movement |
| `80 80 dx dy` | Travel, followed by two signed movement bytes |
| `80 2A` | Change to the next thread, with no displacement or stored color |
| `80 AD` | Trim away from the return sequence, interpreted by Pyembroidery |
| `80 90` | Trim before return travel, present in Spiralbox |
| `80 FD` | End. Nothing follows it in either original export |

Three Hearts has 1750 sew records and two jumps. Spiralbox has 96 sew
records, 21 jumps and 15 color changes. The counts at offset 16 differ
from both the full encoded operation count and the sew-only count.
Preserve the producer count and other header fields in structural rewrites.
General fresh header generation needs more evidence for that count,
machine limits, and the remaining flags. Keep the end travel and any
companion thread-color file from the source.

Given an original template, preserving its header and repacking both
record widths reproduces its exact bytes. As a separate stitch-stream
vector, the sequence below recovers three sew points `(141,107)`,
`(14,72)`, `(-11,39)` in Y-down coordinates. Pyembroidery 1.5.1
also recovers two jumps, two trims and one color change, in order.

```text
80 7D  80 80 0E 14  7F 81  81 23  80 AD
80 2A  80 80 D8 15  0F 0C  80 90  80 FD
```

### Tarz Studio zero-filled EMD header

[Tarz Studio 2.2.1](https://tarz.online/formats) writes 48 zero bytes
followed by the same signed stitch, travel and control grammar. There
is no initial setup command. It uses `80 AD` for trims, `80 2A` at
color changes and `80 FD` as the final two bytes. Bounds, count and
palette fields are absent. The stitch coordinates use the supplied
export origin and do not require a separate return-to-origin record.

Two Tarz exports, for one thread and fifteen thread blocks, match an
independent re-encoding byte for byte. The files are 74 and 438 bytes.
Pyembroidery 1.5.1 recovers respectively four and sixty stitches,
three and forty-five jumps, two and thirty trims, and zero and
fourteen color changes. These sew coordinates match both FXY
companions. The endpoints are (37,−51) and (−19,−58).

The managed EMD reader requires `JEMD0` and rejects the two literal
zero-filled headers. Giving the same payloads the required magic for
a reader-only compatibility check yields identical events through
both readers. Leave the header entirely zero when authoring this
Tarz dialect. Preserve the populated header when authoring from a
`JEMD0` template.

## ZSK DSZ, Gold Thread GT and Barudan DSB authoring

DSZ and DSB use the 512-byte textual header also found in Tajima DST.
The suffix `.gt` uses the DSZ record layout. All sampled producers begin
with `LA` and `ST`, then provide some or all of `CO`, `+X`, `-X`,
`+Y`, `-Y`, `AX`, `AY`, `MX`, `MY` and `PD`. Write the conventional
header using ASCII values, carriage-return line ends, a byte `1A` after
the last line, and space padding through byte 511 for the checked Wilcom
dialect. A conventional label has sixteen ASCII characters,
padded with spaces. Use the DST extents and endpoint fields in 0.1 mm.
Preserve raw header bytes for structural replay. The publisher files
also include wider labels, floating-point fields, producer-specific
bound values and zero-padded header text.

| Producer | `ST` convention | File end after the last operation |
| --- | --- | --- |
| Wilcom DSZ | Number of three-byte records, including end | `00 00 90 1A` |
| Naan Designs DSZ exports | Number of records before end | `00 00 90 1A` |
| EmbroidePy `*-me.dsz` | Observed zero | `00 00 90 1A 00 00` |
| Wilcom DSB | Number of three-byte records, including end | `F8 00 00 1A` |
| EmbroidePy `*-me.dsb` | Observed zero | `98 00 00 1A 00 00` |

`CO` follows a producer-specific convention. The Wilcom Spiralbox DSZ
has `CO: 15` for 15 pre-end needle changes, and its DSB counterpart has
`CO: 16` for 16 needle selections including the initial selection.
Retain those distinctions when rewriting the header.

DSZ writes three bytes in order `abs(dy), abs(dx), control`. For movement
write `80` for sew or `81` for travel, with bit `40` for negative X and
bit `20` for negative file Y. Set each sign only for a negative
displacement. The file's positive Y points up. For the control-only
records the two magnitude bytes are zero.

| DSZ control | Meaning |
| --- | --- |
| `82` | Stop |
| `83` through `9A` | Twelve zero-based needle indices, two control values each. Index is `(control - 0x83) >> 1`. The first value in each pair is a deterministic choice for new records. |
| `9B` | Trim |
| `90` in the terminal vector | End when a zero-displacement record is followed by `1A` and only optional NUL padding. In the middle of a stream, `90` is an ordinary needle code. |

Pyembroidery emits an extra needle index 6 at the native DSZ terminator.
When the suffix is `1A 00 00`, it reads those bytes as an additional
sew record with `dy=-26` in Y-down coordinates. Treat the observed
terminal vector as framing when validating
the actual design events. The repository's crafted GT file has a final
trim followed by `1A`. Keep that control and terminator convention for
exact replay. Native Gold Thread file headers and end variants remain
unverified.

DSB writes `control, abs(dy), abs(dx)`. The movement rules are the same
except that bit `20` marks negative X and bit `40` marks negative file Y.
Use the following control-only bytes with both magnitudes zero.

| DSB command | Wilcom control | Sign-clear control |
| --- | --- | --- |
| Trim | `E7` | `87` by the low-five-bit rule |
| Stop | `E8` | `88` by the low-five-bit rule |
| Select 1-based needle n | `E8 + n`, n = 1 to 15 | `88 + n`, with codes `89` through `8F` observed |
| End | `F8` | `98` |

DSB sign-clear files sometimes use low-five control value 2 for travel.
Preserve those records on replay. The repository reads both control
dialects. Pyembroidery 1.5.1 stops at the first unrecognized sign-clear
control. Where either format has a leading needle selection, keep it even
if the first visible color block would remain unchanged.

Limit fresh-write component magnitudes to 127, consistent with the
checked files and the probe-based DST/DSZ/DSB discriminator. Emit split
travel pieces for larger jumps. Preserve any supplied movement packet
boundaries on exact replay. The files carry needle IDs and placement
metadata, with no RGB thread table in the samples.

### DSZ and DSB acceptance vectors

The DSZ set contains the three [Naan Designs](https://www.naandesigns.com/sample)
exports and the Wilcom and EmbroidePy fixtures. The 2495, 3147 and 1757
pre-end records in the Naan files agree with their respective `ST`
fields. Wilcom Spiralbox has 189 DSZ records and 111 DSB records including
end. The `*-me` fixtures demonstrate the sign-clear DSB dialect. Exact
structural repacks preserve the 512-byte header, record bytes and suffix.

A fresh vector for each dialect uses a needle selection followed by
relative Y-down moves `(127,19)` sew, `(-23,127)` travel,
`(-104,-19)` sew and `(0,-127)` travel. Repeat for every accepted DSZ
needle code and every Wilcom DSB needle code. Append trim, stop and the
native end. Pyembroidery recovers all 120 DSZ movement and needle events
and all 75 Wilcom DSB movement and needle events, with exact positions.
A separate `00 00 90` needle record inside the DSZ vector selects index 6
and the reader keeps processing after it. Use [Roidery](https://github.com/lork-fork/Roidery/tree/26e063a14ff145123617429f630dae64379d1e7f/crates/emb-formats/src)
(MIT or Apache-2.0) and Pyembroidery for independent record checks.
Native machine operation, the complete DST field dialects, and native
GT and sign-clear DSB authoring limits remain open.

## Eltac EXY and Fortron FXY authoring

EXY and FXY share a 256-byte header in both paired sample sets.
The record encoding is selected by the format. The
[Embird format list](https://www.embird.net/machine-embroidery-formats/index.htm)
also identifies the numbered E01–E36 and F01–F36 families. The
checked native files use the EXY and FXY extensions.

### Counted header

All multibyte header values below are little-endian. The represented
positions use the coordinate system of the stitch readers, with X
increasing to the right, Y increasing downward, and a unit of
0.1 mm. Negative X bounds in the header use the following order.

| Offset | Type | Field |
| ---: | --- | --- |
| `00` | 128 bytes | ASCII digit zero, `30` repeated. |
| `80` | i16 | Negative of maximum decoded X. |
| `82` | i16 | Minimum decoded Y. |
| `84` | i16 | Negative of minimum decoded X. |
| `86` | i16 | Maximum decoded Y. |
| `88` | u32 | Zero in the checked pairs. Preserve it. |
| `8C` | u32 | Fortron record count including the terminal triplet in both members of each checked pair. |
| `90` | 112 bytes | Zero in the checked pairs. Preserve any supplied bytes. |

The two members of each pair have identical headers. The
Embroidermodder pair has a stored count of 3,495, with 3,495
FXY records and 3,523 EXY records. The Shamrockin pair has a
stored count of 1,492, with 1,492 FXY records and 1,493 EXY
records. An EXY template with unchanged motion can retain this
field exactly. For paired authoring, derive it from the FXY
representation, including any added motion. An independent native
EXY export is needed to establish its standalone count rule.
These headers carry no detected thread colors or text fields.

### Stitch and control records

Both streams start at offset `100` at the origin and use
three-byte records. EXY uses the standard Tajima DST payload
encoding, including its movement bits and the terminal
`00 00 F3`. Preserve the source's sequence of jumps and trims.
The standard DST movement range is −121 through 121 per axis
per record.

FXY uses Y magnitude, X magnitude, control. Set `80` in
the control. Bit `40` negates X and `20` makes displayed Y
positive. Without those bits X is positive and displayed Y is
negative. Low five bits zero sew and low five bits one move
without sewing. One magnitude byte can hold up to 255. Both
original FXY files use `00 00 9B` for trim and terminate
with `00 00 91`. The latter occurs exactly once in each
file. The [libembroidery FXY reader](https://github.com/Embroidermodder/libembroidery/blob/main/format-fxy.c)
stops at `91`. The generic Z reader used by pyembroidery and
the managed repository reader interprets `91` as needle selection
before it ends at EOF. Recognize `91` as the terminator in the
counted profile.

The generic Z readers also recognize stops and needle changes
listed under DSZ. Stop and needle bytes for the counted profile
require additional producer samples. Preserve movement and trim
ordering from the authored pattern.

### Authoring vectors

- The four originals in the
  [Embroidermodder sample corpus](https://github.com/Embroidermodder/website/tree/main/manual/samples)
  reserialize byte for byte. The two formats have identical sew
  positions within each pair. The companion DST has all 3,407
  Embroidermodder sew positions exactly, and all 1,473
  Shamrockin positions after adding (-1,39) to the DST positions.
  Both paired profiles return to the origin at their terminal.
- Prepend two relative FXY moves of (150,-60), written
  `3C 96 81` twice, or four relative EXY jumps of
  (75,-30). Preserve all original records. Both payloads move the
  entire pattern and terminal by (+300,-120). Recompute the four
  bounds and set both headers' count to 3,497 for Embroidermodder
  or 1,494 for Shamrockin. Pay attention to the signed X bound
  order when the entire design has positive X.
- The rewritten files recover all sew positions in both
  pyembroidery and the managed reader when dispatched through the
  corresponding format reader, with identical data under EXY,
  E00–E02, FXY and F00–F02 names. The current FXY readers also
  emit an extra zero-based needle index 7 at the terminal.

### Tarz Studio zero-filled header

[Tarz Studio 2.2.1](https://tarz.online/formats) exports a second profile
with 256 literal `00` bytes before either stitch stream. Leave the entire
header zero. Bounds, count, label, hoop information and thread palette
have no assigned fields in this profile. The optional color worksheet
is a separate HTML and PNG export. It does not enter the file's record
stream.

Both carriers can represent the same geometry. For EXY, write Tajima
records in sewing order, with `00 00 C3` between thread blocks and
`00 00 F3` at EOF. The trim sequence in both checked Tarz EXY outputs is
`82 41 83 82 82 83 82 41 83`. This is a sequence of three movements whose
net displacement is zero. Keep existing DST encodings on structural
rewrites. The native EXY exporter leaves the header count at zero even
when the record count is nonzero and differs from the companion FXY.

For FXY, write the same Y magnitude, X magnitude and sign layout as the
counted profile, with bit `80` clear for ordinary stitch and jump records.
Use the following zero-motion controls.

| Control byte | Tarz role |
| --- | --- |
| `83` through `99`, odd values | Select physical needle 1 through 12 as `83 + 2 * (needle - 1)`. The first selection precedes the first movement. |
| `9B` | Trim at the current position. |
| `10` | End of file. |

Tarz's automatic needle assignment cycles through 1 to 12 and returns
to 1 at the thirteenth thread block. Accept explicit needle selection
within that range when the author supplies it. Do not stop on `91` in
this profile, where it selects needle 8. The managed reader exposes
that selection as zero-based index 7. Only the counted profile uses
`00 00 91` as a confirmed terminator. Both current typed readers
accept the zero-filled headers. Their respective signature probes
reject them, so select the reader with the known format.

### Verified Tarz vectors

Two synthetic Tajima inputs produced paired native EXY and FXY
exports of one and fifteen thread blocks in the offline Tarz Studio
2.2.1 Linux application. A third, ten-thread source produced a separate
native FXY export. All five exports replay byte for byte. Pyembroidery
1.5.1 and the managed reader give the same paths and event types in
each carrier, with trim inference at three jumps for EXY. The paired
files give identical sew coordinates and identical endpoints.

| Vector | EXY | FXY | Result |
| --- | ---: | ---: | --- |
| One thread | 14 records | 11 records | Four identical sew positions and two trims. End at (37,−51). |
| Fifteen thread blocks | 210 records | 151 records | Sixty identical sew positions, thirty trims and end at (−19,−58). EXY has 14 color changes. FXY selects needles 1–12, then 1–3. |
| Ten thread blocks | — | 271 records | Thirty-six stitches, 196 jumps, 28 trims, ten needle selections and end at (−31,−136). |

After the 256 zero bytes, use these full one-thread payloads.

```text
EXY  286887 150103 066903 824183 828283 824183 81A59B
     61659B 862403 548A27 824183 828283 824183 0000F3
FXY  000083 212D01 090D20 181040 00009B 323261 313261
     1C2300 4A3C00 00009B 000010
```

Given these payloads, the four sew positions are (58,−24), (42,−48),
(−23,23) and (37,−51). Inserting an EXY jump `86 64 83` at the
start of the payload, or an FXY jump `19 23 01` after the initial
needle selection, shifts every sew point by (+35,−25) and leaves the
headers zero. Both readers give the expected translated positions
and terminal.

Physical machine motion limits and all numbered or split-job
variants remain to be verified.

## Janome JPX authoring

This profile covers the stitch-only and JPEG-preview variants published by Janome and Sew4Home. All multibyte fields are little-endian. The sample header has a 60-byte fixed part followed by two tables using the same thread-change count N. Offset zero is the stitch-stream position, with no leading magic.

| Offset | Type | Field |
| --- | --- | --- |
| 0x00 | u32 | Stitch start, `80 + 52*N` |
| 0x04, 0x08 | u32 each | Observed values 1 and 0 |
| 0x0C | u32 | Optional absolute preview-record offset, zero for stitch-only |
| 0x10 | 16 bytes | ASCII timestamp `yyyyMMddHHmmss` and two zero bytes |
| 0x20 | u32 | Thread-change block count N, including the initial thread |
| 0x24 | u32 | Number of 16-bit words in the stitch stream through the end marker |
| 0x28 | u32 | Hoop selector. Observed 28, 29, 37 and 65535 |
| 0x2C | 4 × u32 | Left, top, right, bottom distances from the stitch origin in tenths of a millimetre |
| 0x3C | N × u32 | Janome JEF palette indices in sewing order |
| 60 + 4*N | N × u32 | Record type values, all 13 in the verified profiles |
| 60 + 8*N | u32 | Detailed thread record count, equal to N |
| 64 + 8*N | N × 44 bytes | Detailed thread records, in sewing order |
| 64 + 52*N | 16 bytes | ASCII `JANOME` and ten zero bytes |
| 80 + 52*N | Variable | Stitch commands |

The four extents are `max(0,-minX), max(0,-minY), max(0,maxX), max(0,maxY)` with X rightward and Y downward, the library coordinates. Every sampled pattern gives the same extents for its sewing points as for all positions including jumps. Keep a supplied hoop selector as metadata. These samples do not establish the full machine-specific hoop mapping.

A detailed thread record contains a zero-based sequence index, a packed `0x09RRGGBB` word, a u32 thread catalogue number, and a 32-byte zero-padded name, observed ASCII. For fresh files use explicit thread metadata when available. Choose the nearest JEF palette index for the front table as in the paired JEF exports, and keep the original RGB for the detailed record. Preserve both tables even when their colors differ. Values beyond the observed name encoding and the `0x09` tag require other specimens.

Use signed byte deltas in tenths of a millimetre, storing X and negative Y. Stitch deltas use a normal two-byte record. Keep the encoded X in −127 through 127 because `0x80` starts a control. Split larger steps into smaller moves of the same kind. A jump is `80 02 dx dy`. A color change is `80 01 00 00`. Write a separate jump if moving at the change, since the current JPX reader applies a combined move only when both deltas are nonzero. The observed end record is exactly `80 10`, two bytes. Count it as one word. Bound the reader to the stitch word count or the preview offset so a preview marker cannot become an accidental stitch. Preserve any post-terminator padding verbatim.

For a preview, place `JPX 00` at the absolute offset in field `0x0C`. Here `JPX 00` means the three ASCII bytes followed by a literal zero. Write the JPEG byte length as u32, two zero u32 words, then the original JPEG from SOI through EOI. Compute the offset after writing optional stitch padding. Three samples place the preview header immediately after the end command. Tiger inserts two zero bytes and points past them. One stitch-only sample has two zero bytes after its end command. Preserve those distinctions and any unknown trailer data during a structural rewrite. Decode previews separately from stitch rendering.

### Verified JPX behavior

Given either observed JPX variant, a structural read and re-emission reproduces the original bytes. This was checked on nine publisher designs spanning thread counts 4, 6, 8, 16 and 30. The four designs with paired JEF files have identical stitch payloads through `80 10`. Pyembroidery 1.5.1 read the same stitch events and positions through both carriers with JEF trim inference disabled.

Given a fresh 200-byte fixture with timestamp `20261229140000`, two thread rows and no preview, Pyembroidery reads the expected stitches, change, jump and end. Use hoop 37, extents (0,7,15,2), palette indices (2,1) and detailed rows (0,0x09FFFFFF,1,White) and (1,0x09000000,2,Black). The stitch stream is `0a fb 05 07 80 01 00 00 80 02 fa fe 04 f9 80 10`, representing stitch (10,5), stitch (15,−2), color change, jump (9,0), stitch (13,7) and end, with absolute coordinates. The file SHA-256 is `d47e8ba1f64f6656019b88afa1055dcf3083c3189d5bbfe51cbdd47866b9743a`. Adding two zero padding bytes and the 19,219-byte Bird JPEG yields an independently readable stitch stream with a preview record at offset 202. The resulting SHA-256 is `be7b033cc5c5950ef41ca361eca442b577b38135284db3eba1b7b479d207b8eb`.

The stroke grammar comes from the MIT pyembroidery reader and paired JEF exports. The remaining fields are derived from published native files. Janome's documentation also describes Cutwork JPX. Cutter commands, enhanced object metadata and import on a physical machine require separate evidence. [Pyembroidery](https://github.com/EmbroidePy/pyembroidery) [Janome embroidery format overview](https://www.janome.com/create-learn/janome-embroidery-formats/) [Groovy designs](https://sew4home.com/feelin-groovy-machine-embroidery-set/) [Peace designs](https://sew4home.com/wp-content/uploads/sew4home_files/s4h-peace-pillow-set_download.htm).

### Tarz Studio compact JPX

[Tarz Studio 2.2.1](https://tarz.online/formats) exports a compact,
stitch-only carrier. Use a zero-filled 60-byte fixed header with
the following little-endian u32 values populated. Follow it immediately
with the palette index table and stitch stream.

| Offset | Field |
| ---: | --- |
| `00` | Stitch start, `60 + 4*N`. |
| `20` | Number of thread blocks N, including the initial thread. |
| `3C` | N Janome JEF palette indices in sewing order, one u32 each. |

Leave the timestamp, geometry, hoop, preview offset and stitch word
count zero. The compact header has no second color table, detailed
thread records or `JANOME` label. Store color metadata as the palette
indices. Keep any detailed color records or preview in the larger
publisher profile when the input contains them.

Use the same stitch, jump and stationary color-change encodings as
the publisher files. Represent a trim with the three zero-net jumps
`80 02 02 FE 80 02 FC 04 80 02 02 FE`. Finish with `80 10 00 00`,
the end marker and two zero bytes. This profile relies on the end
marker for termination. Both readers expose the trim triplet as
jumps and preserve the original position after it.

One- and fifteen-thread Tarz files are 108 and 840 bytes. Their stitch
streams begin at 64 and 120 respectively. Both samples replay byte
for byte. Pyembroidery 1.5.1 and the managed reader recover all 14
and 210 events respectively, including the final event, and all
palette indices. The files have four and sixty stitches, nine
and 135 jumps, and zero and fourteen color changes. Their sew points
match the same designs' FXY exports. Replacing the first palette
index with 77 changed the decoded thread in both files while
preserving every stitch event.

The one-thread file uses palette index 58 and the following payload at
offset 64.

```text
80 02 2D 21  0D F7  F0 18  80 02 02 FE  80 02 FC 04
80 02 02 FE  80 02 CE CE  80 02 CE CF  23 1C  3C 4A
80 02 02 FE  80 02 FC 04  80 02 02 FE  80 10 00 00
```

## Ameco NEW, Gunold STC and Inbro INB authoring

The checked profiles use relative positions in 0.1 mm, with displayed
Y increasing downward. The two multiformat sample sets use equivalent
move sequences in all three formats and their FXY counterparts.
[Format names in Embird](https://www.embird.net/machine-embroidery-formats/index.htm).

### Ameco NEW

The header is one little-endian u16, counting complete three-byte
records before the terminal pair. It is 3,494 and 1,491 in the two
originals. The payload is X magnitude, Y magnitude and control.
Use bit `40` for negative X and bit `20` for positive displayed
Y. Set bit `80` in the checked profile. The low five bits encode
the operation. Zero sews and one moves without sewing.
Both exports write exactly two consecutive `00 00 91` records at
the end. Keep both records and exclude both from the count.

Both examples carry zero-motion `00 00 9B` at the same positions
as the corresponding FXY trims, 14 and two times respectively.
The generic NEW readers map `9B` to color change. Keep the physical
record on replay. The native distinction between trim, color and
stop controls needs independent producer evidence.
The two-byte header exposes no other metadata fields.

### Gunold STC

The 40-byte header uses these widths. Preserve the separators and
padding bytes.

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 7 | ASCII `DESIGN:`. |
| 7 | 11 | Space-padded ASCII design name. |
| 18 | 10 | Tab and ASCII `STITCHES:`. |
| 28 | 7 | Right-justified, space-padded ASCII decimal count. |
| 35 | 5 | `0A 0D 00 20 20`. |

Each record has signed two's-complement X, signed two's-complement
negative displayed Y, and a control byte. `01` sews, `00` moves,
and `19` ends. The checked originals write two `00 00 19`
records and count the first one. Their counts are 3,495 and 1,492.
For each FXY trim these exports place a stationary sew, which
adds 14 and two sew events respectively compared with the
companion FXY paths. The current readers interpret other controls
as needle ID equal to control minus two. Neither original
exercises that path. The observed headers have no color table.

### Inbro INB

The first 8,192 bytes precede the record stream. Two originals
have a named header with nonzero geometry and count fields.
`Star.inb` has 8,192 zero bytes. Keep the empty header as its own
profile. All fields below are little-endian.

| Offset | Type | Field |
| ---: | --- | --- |
| 0 | 8 bytes | Fixed-width ASCII name. |
| 8 | 3 bytes | `00 01 00` in both named files. |
| 11 | u32 | Record count before the terminal. |
| 15, 17 | u16 | Width and height in 0.1 mm. |
| 19 | u16 | Value 1 in both named files. |
| 21 | u32 | Jump count plus one in both named files. |
| 25, 27 | u16 | Both 100 in the checked named files. |
| 331 | 4 × u16 | Negative X extent as magnitude, positive X extent, negative Y extent as magnitude, positive Y extent. |

Bytes outside the indicated fields are zero in these named
examples. Preserve any supplied bytes. The two named originals
have respective dimensions 2,225 × 514 and 499 × 493. Their
pre-terminal counts are 3,494 and 1,491. When editing bounds,
retain the file's origin convention. The named profiles' path
extends to both sides of each axis.

Records contain X magnitude, Y magnitude and control. In the
checked files, exactly one of bits `40` and `80` is set:
`40` is negative X and `80` is nonnegative X. For Y, exactly
one of `20` and `10` is set: `20` gives positive displayed
Y and `10` gives nonpositive displayed Y. A zero magnitude
remains stationary with either sign. All 7,539 pre-terminal records
across the three originals follow this complement rule.

The low nibble selects the operation: zero sews, one changes
color with its supplied move, and two jumps. The named files
terminate with `00 00 04`. The zero-header export uses
`00 00 94`, with the complementary flags set, and has a
stationary `00 00 91` color change. FXY trim positions in the
two named files use a stationary sew like the STC profiles.

### Tarz Studio export profiles

[Tarz Studio 2.2.1](https://tarz.online/formats) writes the following
distinct variants. Coordinate units and X and Y directions match the
earlier profiles. The three formats carry geometry and thread changes
or needle selections. The checked files contain no thread palette.
Tarz can export its color worksheet as separate HTML and PNG.

**Ameco NEW.** Write a little-endian u16 counting all records, including
the single `00 00 11` end. Choose the splitting and trim representation
before counting so the encoded length is exactly `2 + 3 * count`.
Retain X and Y sign bits `40` and `20`, but leave `80` clear.
The low five bits are `00` for sew, `01` for jump, `02` for a
stationary color change and `11` for end. Represent a trim with three
consecutive jumps `02 02 21 04 04 41 02 02 21`, giving the deltas
(+2,+2), (−4,−4), and (+2,+2) in 0.1 mm. Both readers expose these as
jumps and keep the path after the trim at the original position.

**Gunold STC.** Write the following alternate 40-byte ASCII header.
It uses spaces throughout, including after the decimal count.

| Offset | Size | Tarz STC field |
| ---: | ---: | --- |
| 0 | 8 | ASCII `DESIGN: `, including its final space. |
| 8 | 8 | Name, left-justified and padded with spaces. Tarz keeps the first eight ASCII characters of a longer name. |
| 16 | 11 | ASCII ` STITCHES: `, including the surrounding spaces. |
| 27 | 13 | Left-justified ASCII decimal count of sew and jump records, padded with spaces. |

Count the three jump records generated for each trim. Exclude needle
selection and the terminal from the count. Emit signed two's-complement
X and negative displayed Y for movement. Use control `01` for sew
and `00` for jump. The trim sequence is `02 FE 00 FC 04 00 02 FE 00`.
Write a zero-motion needle selection before the first movement of each
thread block. The checked file selecting needles 1 through 15 uses the
control `needle + 2` and both readers recover the same needle values.
The terminal is one `00 00 19`. The selection rule is verified through
needle 15. Larger values need producer evidence, especially where the
arithmetic would reach the reserved terminal byte.

**Inbro INB.** The 8,192-byte header is all zero. Use the same axis
magnitudes and sign bits `40` and `20` as Tarz NEW. Leave both
complementary bits `80` and `10` clear. Use a low nibble of `00`
for sew, `01` for stationary color change, `02` for jump and `04`
for end. The trim sequence is `02 02 22 04 04 42 02 02 22`.
Write one terminal `00 00 04`.

The one-thread and fifteen-thread exports have the following physical
record counts. Each profile was rebuilt byte for byte from the header
fields and events. Pyembroidery 1.5.1 and the managed readers recovered
the same movements and event types in all eight files. The three formats
and the FXY companions agree on all four and all sixty sew points in the
two patterns. The patterns end at (37,−51) and (−19,−58). The one-thread
file carries two three-jump trim sequences, and the fifteen-thread file
carries thirty.

| Format | One thread | Fifteen thread blocks | Count field |
| --- | ---: | ---: | --- |
| NEW | 14 records | 210 records | 14 or 210 |
| STC | 15 records | 211 records | 13 or 195 |
| INB | 14 records | 210 records | Blank header |

Two further STC exports used names `A` and `Abcdefghijklmnopqrstuvwxyz`.
They store respectively `A` plus seven spaces and `Abcdefgh` at
offset 8, with byte-identical movement, needle, and terminal records.
The original counted, named, and zero-filled profiles above remain
distinct choices. Machine acceptance and the wider producer limits
need separate evidence.

### Authoring vectors

- The [Embroidermodder sample corpus](https://github.com/Embroidermodder/website/tree/main/manual/samples)
  gives two exact exports of each of NEW and STC and three
  INB exports. The paired FXY streams verify the signed
  movement path and the trim positions in both sets. The NEW
  streams agree record for record with the FXY controls after
  swapping axes in the record bytes and repeating the terminal.
- For each named design, prepend a relative jump of (23,-17)
  and keep the original records. Write NEW count 3,495 or
  1,492, STC count 3,496 or 1,493, and INB count 3,495 or
  1,492. Replace each named STC and INB design field with
  `Probe` padded to its own width. Keep INB width and height,
  increment its travel word and shift all four directional
  extent magnitudes to the new origin-relative values.
  Both readers return the added jump followed by the shifted
  original events, with the terminal displacement preserved.
- For the zero-header version insert `07 09 61` before the
  terminal of `Star.inb`. This changes color and moves
  (-7,9), without modifying the blank header. Both readers
  return the moving color-change event and the new final
  position.

Native machine tests are still needed for the rewrites and the
reader-only control variants, including STC needle selection
and NEW trim and color separation.

## Wilcom EMB (`WilcomEmb`)

An OLE compound file. The design (`DesignDocument`) is encrypted and no open description or
implementation exists, so stitches are not read. The previews are: `TRUEVIEW_ICON`, a uint32 LE
length and a zlib stream of a JPEG (256×256 in the samples), and `DESIGN_ICON`, the same packing
of a 100×100 8-bit BMP. The picture is the TrueView preview, else the design icon. `Contents` is
packed the same way and holds design properties and colourway names, not stitches. Seen in the
samples from e1 to e2006: `\x05SummaryInformation`, `\x05WilcomDesignInformationDDD`, `AUX_INFO`,
`Contents`, `DESIGN_ICON`, `DesignDocument`, `TRUEVIEW_ICON` (the e4 sample has no `Contents`).

## Sources

* pyembroidery 1.5.1 readers and `TbfWriter.py` (MIT, rung 1), converted; also the oracle.
* libembroidery `format-tap.c` (zlib, rung 1) for the TAP writer's layout.
* EMB: the public samples themselves (EmbroidePy, MIT; Embroidermodder `Star.EMB`, zlib),
  inspected with olefile; no vendor software was analysed.

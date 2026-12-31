# Bits & Volts BRO

The checked profiles store relative machine moves, needle selection
and optional design header data. Some original exports split a color
sequence across multiple files. [Wilcom's machine format list](https://docs.wilcom.com/be-embroiderystudio/27/en/OnlineHelp2/Management/formats/formats-7.htm).

## Header

The stream starts at byte 256 in all checked files. The twelve
named originals use the header below. Integer fields are
little-endian. Keep unclassified fields and the remaining space
through byte 255 from the template.

| Offset | Type | Field |
| ---: | --- | --- |
| 0 | Three bytes | `55 01 00`. |
| 3 | Eight bytes | ASCII design name. The original profiles use NUL or truncation within the eight bytes. |
| 11 | u8 | Zero. |
| 12 | u32 | Number of positioning, sew and extended move records, including the initial positioning record. The explicit terminator and its trailer are excluded. |
| 16, 18 | u16 | Full design height and width respectively, in 0.1 mm. Both files of each split design carry the full dimensions. |
| 20 | u8 | The Wilcom profile stores the color-block count in this part, including its initial block. The two EOF-terminated single-color files use zero. |
| 36 | Two bytes | `20 00` in the named originals. |
| 38, 40 | i16 | Producer start fields. Carry them through as supplied. |

A second writer profile, checked with
[Tarz Studio 2.2.1](https://tarz.online/formats), fills all 256
header bytes with zero. Its stream begins with a needle selection.
There is no in-band palette in the checked profiles. The Tarz
export optionally creates a separate color sheet. The current
direct repository reader accepts the zero header. Its registry
signature check requires the named header prefix.

## Stitch stream

Begin at the origin of the current part. A short sew is two
two's-complement bytes, X then wire Y. Displayed Y is the negative
of wire Y. The X byte `80` introduces a control, so the short X
range is -127 through 127. Wire Y can use the full signed byte
range. The coordinate unit is 0.1 mm.

An extended movement has `80`, an envelope byte, a control byte,
then i16 X and i16 wire Y. Colors and terminal records are
selected by the control, as follows.

| Bytes | Behavior |
| --- | --- |
| `80 01 00 dxLo dxHi dyLo dyHi` | Initial positioning record in the named profiles. Apply the full signed displacement to the part origin. |
| `80 01 03` and four displacement bytes | Long movement in the named originals. |
| `80 00 7E` and four displacement bytes | Long movement in the checked Tarz export. Two named originals also use this control with envelope `01` for their final stationary move. |
| `80 ee E1` through `80 ee EF` and four displacement bytes | Select needle 1–15 at the current position and then apply the movement. Wilcom uses envelope `01` and the checked Tarz export uses `00`. All 15 codes were exercised in the compatible-reader vector. |
| `80 02 E0 7E 00 00 00 00` | Wilcom explicit terminal and its five-byte trailer. |
| `80 00 02` | Tarz explicit terminal. |
| EOF after `80 01 7E 00 00 00 00` | Two named single-color exports finish with the counted stationary movement and then EOF. |

The legacy pyembroidery and managed readers skip only the three-byte
initial positioning prefix. They read the two signed words as two
short sew records and displace subsequent points accordingly. Keep
the full seven-byte record and apply it once in the named profile
when implementing the decoder or writer.

The paired Wilcom files `-a` and `-b` share a name and declared
dimensions. The tested first part has nine color blocks. The last
position of part A is the origin of part B, and part B restarts
its needle numbering. Concatenating the parts with that origin
rule preserves the design position and color boundaries. A
standalone part retains its own relative coordinate path.

## Verification

- Nine Wilcom originals in the
  [EmbroidePy samples](https://github.com/EmbroidePy/samples) replay
  byte for byte. Their paired DST files confirm all 44 color
  boundaries including four split points, five complete endpoints
  and the full height and width in every part.
- Three further [Embroidermodder originals](https://github.com/Embroidermodder/website/tree/main/manual/samples)
  also replay exactly. The EOF-terminated logo and Shamrockin
  files give all 3,407 and 1,473 ordered DST sew positions.
  The Shamrockin positions have a fixed translation of (-1,39).
- The Tarz Free-edition BRO export was made from
  `random1-wilcom.DST` with automatic export correction disabled.
  It contains 36 sew records, 290 moves and ten needle selections
  through the direct decoder, and replays byte for byte.
- For each named template replace the eight name bytes with
  `Probe` padded with spaces. Insert two stationary sews
  (`00 00 00 00`) immediately after the seven-byte positioning
  record and increase the u32 count by two. Keep the original
  terminating profile. Both readers recover the added records
  and retain all other events in their compatible interpretation.
- For the zero-header profile, use each needle code 1 through 15
  with a move (300,-200), then `7E` with (-300,200), then
  short moves (127,-127) and (-127,127). Use envelope zero and
  finish with `80 00 02`. Both readers return all 15 needles
  and end at (0,0).

Native machine acceptance, the full preset and device controls,
and other split-part policies need separate evidence.

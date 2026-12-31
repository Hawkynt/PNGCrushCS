# Pfaff MAX embroidery

Issue #1102. The checked MAX profile stores one path of absolute stitch
positions. [mySewnet documents MAX as a machine stitch motif](https://softwarehelp.mysewnet.com/MSW/100/DrawPaint/Topics/Insert_Machine_Stitch.htm).

## Authoring layout

Use little-endian fields. Keep bytes 0 through 212 of the source header
when rebuilding the path. Write the new u32 stitch count at offset
`D5`. Records begin at `D9` and use eight bytes each. The checked file
ends immediately after the counted records.

| Offset | Observed field |
| ---: | --- |
| `00` | `VCSM`. |
| `04`–`D4` | Template metadata. Preserve fields without a verified interpretation. |
| `6C` | ASCII thread catalog text `1378`, followed by zero bytes. |
| `98` | ASCII thread product text `Madeira Rayon 40`, followed by zero bytes. |
| `C3` | Nine ASCII bytes `130/705 H`, matching the needle designation. |
| `D5` | u32 count of eight-byte records. |

Each record has signed two's-complement 24-bit X, a side byte,
signed two's-complement 24-bit Y and a side byte. Use the axis
coordinates directly. Both side bytes are zero in all 1,473 native
records. The checked profile has one sew event per record and ends
after the count. Keep the two side bytes on replay and use zero for
additional sew records in this profile. Bounds are computed from the
positions. The paired DST confirms the raw unit is 0.1 mm, with the
same axis directions. Pyembroidery scales both axes by 1.235 when
reading MAX. Use that factor only when comparing with its output.

The corresponding libembroidery reader uses the counted coordinate
layout. Its MAX writer emits a header without the count and puts the
side bytes before the coordinates. Use the native counted layout.
[libembroidery MAX](https://github.com/Embroidermodder/libembroidery/blob/main/format-max.c).

## Verification

- The [Embroidermodder MAX and DST samples](https://github.com/Embroidermodder/website/tree/main/manual/samples/shamrockin)
  contain 1,473 matching sew positions. Subtracting (831,339) from every
  raw MAX point gives the DST sequence exactly. The original MAX rebuilds
  byte for byte with the counted layout.
- For a geometry and text edit, translate every MAX point by
  (-900,-300), replace the four catalog bytes with `2406` and the
  16 product bytes with `Probe thread 040`. Add one sew point at
  (-137,145) and write count 1,474 at `D5`. The managed reader
  recovers all 1,474 raw positions and pyembroidery recovers the
  same positions at its scale. Both readers accept the
  negative coordinates and enlarged record area.

The header template supports preserving other settings verbatim.
Native application and machine acceptance, the full size and encoding
of the text fields, the side-byte meanings and other revisions need
further samples.

# Barudan / Sunstar DAT

Issue #1093. The `.dat` extension is shared by several unrelated formats.
The current reader implements Barudan and Sunstar. The Star stream below
has a separate record order and sign encoding. All positions are relative,
in 0.1 mm, with X increasing right and displayed Y increasing down.

## Barudan

Write the records of [Barudan U01](../U01/SPEC.md) starting at byte zero.
Exclude the 256-byte U01 header. Each record stores the control, absolute
Y step and absolute X step, in that order. Bit 7 is set in every control.
Bit 5 selects negative X and bit 6 selects positive displayed Y. Both
magnitudes range from 0 through 255. Preserve the sign bits of source
records with a zero magnitude when re-emitting a file.

| Low five bits | Operation |
| --- | --- |
| `00` | Sew the move. |
| `01` | Travel without sewing. |
| `02`, `03` | Select fast speed, then sew or travel respectively if the step is nonzero. |
| `04`, `05` | Select slow speed, then sew or travel respectively if the step is nonzero. |
| `06`, `07` | Trim top or bobbin thread respectively, then travel if the step is nonzero. |
| `08` | Stop, then travel if the step is nonzero. |
| `09`–`17` | Select needle 1–15, then travel if the step is nonzero. |
| `18` | End. The verified export writes `F8 00 00` at EOF. |

For new files, write speed, trim, stop and needle commands at their
requested coordinates. An attached displacement takes place after the
command. Large displacements need several records of the same motion
kind within the selected machine's limits. Maintain the needle numbers
when a design returns to a thread. The headerless stream has no RGB,
text, bounds or record count fields.

[Tarz Studio Free 2.2.1](https://tarz.online/formats) exported this profile
from `random1-wilcom.DST`, with automatic correction disabled. It wrote
36 sews, 196 travels, 28 `07` trims, ten needle selections numbered
1 through 10, and the terminal. The lead needle and the last trim are
stationary. The 271 records replay byte for byte. The Tarz export keeps
both sign bits set on these zero-position controls.

A checked edit after the lead needle inserts `A1 FF FF 80 FF FF`.
It travels to (-255,255), sews back to (0,0), and preserves the remaining
path. A separate vector issues each command `01` through `17` with
zero motion, sews to (17,-29) with `80 1D 11` and ends with `F8 00 00`.
The managed DAT reader and the pyembroidery U01 reader agree on every
event for the export and both vectors when pyembroidery is given a U01
header before the records. The standalone pyembroidery DAT reader fails
on needle selections because it calls a missing `needle_out` method.

## Sunstar

Use a 256-byte header followed by three-byte records. The original logo
and Shamrockin headers are identical aside from the count. The word at
byte 2 is little-endian and equals the complete number of three-byte
records, including the terminal, in both originals. Bytes 4–5 are zero
in both. Counts beyond 65,535 and the width of the field at that limit
need further samples.

| Offset | Observed bytes |
| ---: | --- |
| 2 | `9A 0D` in the logo, `C7 05` in Shamrockin. |
| 8, 10 | `64 00` at each offset. |
| 12 | `19 00 00 00`. |
| 18 | `10 27`. |
| 24 | `08 00 AA 55`. |
| 36 | `0D 06 00 00`. |
| Other bytes | Zero in both checked originals. |

Keep the opaque header bytes from the selected template and recalculate
the count on edits. The checked header has no identified thread palette,
name or machine dimensions. Neither the managed nor the pyembroidery
reader uses its count when parsing, so verify the count separately.

Records store X, wire Y, and control. Both axis bytes are sign-magnitude,
with the high bit indicating negative. Wire Y increases upward, so negate
it for display. Each axis admits -127 through 127. Preserve negative zeros
when replaying a template. A stationary control followed by a moving
record can also be expressed as a trim or color change with attached travel.

| Control | Operation |
| --- | --- |
| `07` | Sew the move. |
| `84` | Sew the move using the alternate control. All thirteen occur at the first sew after one or more travel records. |
| `04` | Travel without sewing. |
| `80` | Trim at the previous position, then travel if the step is nonzero. |
| `87` | Change to the next color at the previous position, then travel if the step is nonzero. |
| `00` | End. Both originals end at `00 00 00`. |

Both original headers and all 4,961 records replay byte for byte. For
both files, insert `FF FF 04 00 00 07` immediately after the header and
increase the record count by two. The two readers recover the new travel
and sew at (-127,127) and every subsequent event is translated by that
vector. The originals contain 13 `84` sews, 13 color changes and 14 trim
records in total. Keep a supplied `84` control on a template edit. Its
producer meaning and the purpose of the other nonzero header fields
need additional exports.

## Headerless Star stream

The 7,638-byte `Star.dat` has 2,546 three-byte records from offset zero.
Each record is displayed Y displacement as a signed byte, negative X
displacement as a signed byte, then one control byte. Displayed Y ranges
from -128 through 127 and X ranges from -127 through 128. There is no
header, padding or embedded palette. Keep the end record at EOF.

| Control | Operation in `Star.dat` |
| --- | --- |
| `00` | Travel without sewing. |
| `01` | Sew the move. |
| `09` | Stationary color change. |
| `08` | Stationary control near the final return. Preserve it in template edits. |
| `10` | Stationary end record. |

Re-emitting the records reproduces every byte. All 2,540 sew positions,
the color change at (1,151) and the endpoint (0,0) agree with the
independent `Star.10O` stitch stream. The `08` control occurs once at
(1,138), between the last sew and two final travels. Prepending
`80 80 00` shifts every later event by (128,-128) while preserving the
record structure. The managed DAT reader currently rejects this dialect.
Its machine name, the purpose of `08`, and other supported controls
require additional originals or an identified native exporter.

## Reader detection and sources

The current reader tries headerless Barudan first and Sunstar at byte 256
second. DAT shares its extension with non-embroidery formats. Registry
recognition requires a consistent series of Barudan record controls or a
complete Sunstar parse with at least eight sews and at most 24 trailing
bytes. The standalone reader requires a terminating control and a design that
sews. The current Barudan reader also accepts unknown high-bit controls
as termination. Sunstar recognition from the whole file matters because
the usual peek cannot reach its records. Star recognition needs a separate strict
record check before it can share the extension.

The Barudan and Sunstar readers were converted from the MIT pyembroidery
1.5.1 `DatReader.py`. The command comparison uses its DAT and U01 readers.
The native sample comparisons use `Embroidermodder.dat`, `shamrockin.dat`,
`Star.dat` and the paired `Star.10O`. Hardware acceptance, machine motion
limits, and Sunstar header options remain open.
[Pyembroidery](https://github.com/EmbroidePy/pyembroidery)
[Embroidermodder samples](https://github.com/Embroidermodder/website/tree/8911a22af7b41609fb302c78f5605bfee745df21/manual/samples)

# Mitsubishi MIT

This profile is a headerless stream of relative embroidery motions and
section controls. It uses 0.2 mm coordinate steps. There is no count,
name, bounds block or thread palette in either checked original.

## Record layout

Each record is two bytes. In the first byte place the absolute X
magnitude in bits 0–4, the high two control bits in bits 5–6 and the
negative X sign in bit 7. The second byte stores the absolute Y
magnitude in bits 0–4, the low two control bits in bits 5–6 and the
positive displayed Y sign in bit 7. Displayed Y increases downward.
Setting a sign bit for a zero magnitude leaves the position unchanged.
Preserve the source sign bits when replaying an existing record.

In coordinates measured in 0.1 mm, the magnitudes encode 0, 2, 4 and
so on through 62. The control is `((first & 0x60) >> 3) | ((second &
0x60) >> 5)`. Encode larger travel with several travel records at the
same total displacement. For conversion from another grid, quantize
absolute target points before computing relative steps. The paired
originals establish the maximum rounding difference. They leave the
producer's tie rule open.

| Control | Observed operation |
| --- | --- |
| `0C` | Travel to the next relative position without sewing. |
| `04` | Start a new sewing section with stationary `20 00` after travel. |
| `05` | Sew one of the first four motions in a new section. The first sew can be stationary. |
| `07` | Sew one of the subsequent motions in the section. |
| `08` | Stationary `40 00` after sewing and before travel. In both paired exports this boundary corresponds to an FXY trim. |
| `00` | Stationary `00 00` at EOF. |

The initial travel starts at (0,0). In all thirteen observed sewing
sections the travel is followed by `04`, exactly four `05` records,
and then `07` sews. All thirteen `08` records follow a `07` sew and
precede `0C` travel. Both designs travel back to (0,0) before their
single terminal record. Preserve the observed ordering and counts for
template edits. New section creation with other numbers of lead sews
requires native machine or producer evidence. The 6.2 mm packed step
agrees with the [PLK Standard setting in the Stitch Era manual](https://www.sierra-software.com/Downloads/Manuals/ERA17-9.pdf#page=426).

The current managed and pyembroidery readers project `04` as a sew
and `08` after `07` as a color change. They each emit a second end at
EOF. A writer should emit one stationary wire terminal. The paired
files support a distinct section and trim representation in a faithful
decoder. The original bytes remain authoritative for a structural
rewrite. There is no verified standalone needle or color-selection
record in this profile.

## Verification

- `Embroidermodder.mit` contains 3,563 records. It has 3,407 `05` and
  `07` sews, 131 travels, twelve starts and twelve `08` boundaries.
  `shamrockin.mit` contains 1,492 records, including 1,473 sews, sixteen
  travels, one start and one `08` boundary. Both files replay byte for
  byte.
- Every sew after excluding the stationary `04` records matches the
  corresponding sew in the paired FXY export to within 0.1 mm per
  axis. Every `08` has an FXY trim after the same sew. The FXY streams
  have no color changes. Geometry and trims use the corresponding
  independent stitch records. [Embroidermodder samples](https://github.com/Embroidermodder/website/tree/8911a22af7b41609fb302c78f5605bfee745df21/manual/samples).
- Prefix each original with `6C 08` to translate the entire path by
  (24,-16) using `0C` travel. Both current readers recover the added
  travel and all subsequent positions with that translation. The
  original section markers and terminator remain in place.
- The limit vector `FF 9F 20 00 3F 3F 20 20 20 20 20 20 BF FF 40 00
  7F 1F 00 00` exercises both signs at 6.2 mm, zero-step sews and the
  observed section vocabulary. The path travels to (-62,62), sews
  to (0,0), sews back to (-62,62), then travels home after `08`.
  Both current readers agree on their event projection.

Additional producer revisions, other controls and machine acceptance
remain open. The compatible decoder uses the MIT-licensed pyembroidery
1.5.1 record grammar. [Pyembroidery](https://github.com/EmbroidePy/pyembroidery).

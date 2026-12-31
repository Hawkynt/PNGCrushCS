# Pfaff KSM embroidery

Issue #1102. KSM stores relative needle motion and machine controls. The
checked Wilcom and `-me` profiles share the record layout and use different
travel framing. Wilcom documents KSM separately from the other Pfaff
formats. [Wilcom Truesizer format list](https://help.wilcom.com/portal/en/kb/wilcom-international/wilcom-truesizer/finalize-designs/articles/embroidery-file-formats).

## Header and records

A 512-byte header is followed immediately by three-byte records. The five
`*-wilcom.KSM` files have 256 bytes of ASCII spaces followed by 256 zero
bytes. The five `*-me.ksm` files have 512 zero bytes. Keep the exact header
for replay. Neither observed header stores extents, a stitch count, a
palette or an identifier. Derive bounds and counts from the motion. The
consumer supplies the physical thread colors for the needle slots.

The bytes of each record are unsigned Y magnitude, unsigned X magnitude and
the control. Positions start at (0,0) and increments are in 0.1 mm.
With Y increasing downward, bit `20` makes Y positive and bit `40` makes X
negative. With those bits clear, Y is negative and X is positive. Both
signs have the same effect on a zero magnitude. Set bit `80` for these
exporter profiles. Read the operation from the low five bits. The wire
holds magnitudes up to 255 per axis. The producer's physical stitch limits
need separate evidence.

## Observed exporter profiles

| Operation | Meaning or placement in the checked originals |
| --- | --- |
| `00` | Undecorated motion. The surrounding controls determine sewing or travel. Wilcom also uses a zero-motion record at the end of a travel run. |
| `07` | Zero-motion setup record before the initial needle selection in all ten files. |
| `08` | Final record. Apply its displacement before ending. Wilcom uses zero motion. Two `-me` samples carry their final sewn move in this record. |
| `09`, `0A` | The `-me` profile opens a travel run with zero-motion `09`. Intermediate motion uses `00`. The last displacement of the run uses `0A`. These pairs follow a needle selection or trim. |
| `0B`–`10` | Select needle 1–6. A nonzero displacement takes place before selecting the needle. The originals all select needle 1 after the setup record. |
| `13` | Trim in the two scene designs. The record carries the last displacement before the trim. Keep the following travel sequence. |
| `17`, `18` | First and last records of a split long move. The intermediate records use `00`. In the random designs, matching DST exports divide these moves into jumps followed by a stitch at the endpoint. |
| `19` | Resume control used after a needle selection or after a `09`/`0A` travel run. May be stationary or carry the first displacement toward the next sewn point. Keep the producer's placement and displacement in reconstructed streams. |
| `1B` | Wilcom writes zero-motion `1B` immediately before the final `08`. The five `-me` exports end without it. |
| `1D`, `1E` | Select needle 7 and 8 in the native eight-needle sequence. Both follow `10` and precede the next `0B` in the checked sequences. These records coincide with the corresponding DST color changes, including two moving `1E` records in `spiralbox-me.ksm`. |

For example, the first two blocks of `spiralbox-wilcom.KSM` reuse this
travel after the first color change at (0,0): `21 0E A0` reaches (14,33),
`00 00 80` stays there and `5C 27 F9` reaches (-25,125).
The DST sibling jumps to (14,33), stitches there, then stitches at
(-25,125). The `-me` export interposes explicit travel-open and travel-close
controls. In `spiralbox-me.ksm`, the first color change at (76,-50) is
`00 64 CC`, which sews the final X displacement before the needle change.
Then `00 00 89 21 0E AA 5C 27 F9` travels to (90,-17) and proceeds to
(51,75). Those are the travel landing and the next sewn endpoint in the
companion DST.

Structural authoring can use either header profile and preserve each
record's flags, controls and decomposition. When changing a displacement,
preserve its control and update the axis signs independently. Move counts
may change without adjusting the header in the checked profiles.

## Existing decoder conventions

The compatible reader in [pyembroidery 1.5.1](https://github.com/EmbroidePy/pyembroidery/blob/1.5.1/pyembroidery/KsmReader.py)
and the repository reader handle a subset of the native controls.
They apply each nonzero displacement using the current sewing or travel
state before acting on the low bits. In this interpretation, `07`,
`13` and `1D` enter travel, with a trim event after sewing has started.
Needle selection enters travel. `17`, `18`, `19` and `1B` return
to sewing after applying the displacement. `05` emits a stop after
the move without changing the state. These readers accept selections
1–8 encoded as `0B`–`12`. `11` and `12` were exercised in a
synthetic vector. The originals use `1D` and `1E` for those two slots.

The compatible readers end on `09`, `0A` or `1E`, which truncates
most of this corpus. Use the native profile's control sequence when
preserving one of those originals. A zero header is valid for extension-
directed loading. It needs additional record evidence for content detection.

## Authoring vectors

- All ten KSM files from the
  [EmbroidePy sample corpus](https://github.com/EmbroidePy/samples) replay
  byte for byte, including all 1,456 records. A DST decoder independently
  recovers all 88 subsequent color-change positions and all ten final
  positions from the matching exports.
- For each template, insert `1D 11 E0` immediately after the initial
  `00 00 8B`. This adds relative travel (-17,29) before the design.
  Retain every original stitch record after the insert. The 88 later
  color-change positions and ten final positions move by exactly (-17,29).
  Both headers retain all 512 bytes.
- For a compatible-reader vector, use the space/zero header and the
  following (X, Y, low control) records. Hexadecimal values are written
  with `0x`. Always set bit `80` and derive the axis signs.

  ```text
  (0,0,0x07) (0,0,0x0B) (-7,8,0) (0,0,0x19)
  (255,255,0) (-255,255,0) (-255,-255,0x17) (255,-255,0x18)
  (0,0,0x05) (2,-3,0x13) (5,-1,0) (0,0,0x1D)
  (-32,16,0) (16,-32,0x19) (1,1,0)
  Then for c = 0x0C through 0x12: (0,0,c) (3,-4,0x19) (1,1,0)
  (0,0,0x1B) (1,-1,0x08)
  ```

  Pyembroidery returns 37 events. It emits needle IDs 1–8 in order,
  stops at (-7,8), trims at (-5,5) and (0,4), and ends at (14,-33).
  The vector exercises both signs, the full byte magnitude, zero-motion
  commands and displacement carried by a command, including the final one.

Native machine tests are still needed for physical motion limits, stop
behavior, special functions, and exactly how both exporters choose their
long-move and resume records. Additional headers or metadata require
examples that carry those fields.

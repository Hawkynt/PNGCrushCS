# ZSK TC transport code

Issue #1107. ZSK TC stores expanded machine stitches, thread assignments
and design information. The authoring profiles below cover older `Z01`
exports and current `Z00` files from Wilcom, BasePac, EPCwin and a T8 unit.
ZSK also describes device and head settings that can occur in a design.
[ZSK transport-code overview](https://www.zsk.de/en/service/embroidery-knowledge/z00-embroidery-file-format/).

## Framing

Each leading block is byte `F0`, a big-endian u16 payload length and
exactly that many payload bytes. Blocks follow contiguously. The common
design block starts `F0 01 CA 00 01`, with 458 payload bytes. A file can
carry several more blocks after it. The next byte after the final block
starts the three-byte machine records. All checked files end the record
stream with `20 FF 00`. The two-byte block types below refer to the first
two bytes of each payload.

| Block type | Payload size | Observed use |
| --- | ---: | --- |
| `00 01` | 458 | Design information and record count. |
| `01 00` | 20 | EPCwin-specific block before the threads. Preserve its payload. |
| `01 02` | 23 | T8 and BasePac block before the threads. Preserve its payload. |
| `02 00` | 73 | Thread slot, RGB and optional text. |
| `04 01` | 55 | Four blocks in the five T8 or EPCwin technical files. The third byte is an ID, followed by RGB, a further byte, text including `Circle`, and a five-byte trailer. Preserve each block. |
| `0B 00` | 6 | Optional T8 block. The checked instance is `0B 00 00 00 08 55`. |

Write each block length from its own payload. Preserve unknown blocks and
their ordering. In particular, keep the setup block ahead of threads and
any additional device metadata after the thread table when rebuilding a
checked file.

## Design block

Offsets are relative to the payload, with the type at offset 0.
The checked files use fixed-width ASCII text padded with spaces.

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 2 | Type `00 01`. |
| 2 | 10 | Producer text including `Wilcom`, `ZSK_EPCwin`, `BasePac10.` or `ZSKT8SWOPT`, or spaces. |
| 12 | 10 | Design identifier and adjacent producer fields. EPCwin and T8 write padded numeric identifiers with further text at 20–21. Preserve the region as supplied. |
| 22 | 60 | Design name region. The originals contain the filename stem, an edited name or spaces. |
| 82 | 60 | Attribution region. EPCwin and T8 may place a name here. |
| 142 | 105 | Profile text and padding. Ordinary exports put `01.00` at 142. Some T8 and EPCwin files repeat the attribution at 147. |
| 247 | 10 | Profile text, such as `STANDARD`, `KOMBI` or `MT_STANDAR`. |
| 257 | 2 | Producer field. Preserve it. |
| 259 | 45 | Three 15-byte date/time slots in `dd.MM.yyyyHH:mm` appearance. A one-digit hour can have a leading space. Empty slots are space-filled. |
| 304 | 2 | Big-endian profile word, observed values 0, 3 and 5. |
| 306 | 2 | Big-endian auxiliary word, zero in the `-me` series and 127 in the checked EPCwin, T8 and BasePac files, with variable values in Wilcom. Preserve it. |
| 308 | 4 | Big-endian unsigned record count, including controls and terminator. |
| 312 | 24 | Six big-endian signed i32 values for four extent coordinates and two endpoint coordinates. |
| 336 | 122 | Two zero bytes and space padding in the checked files. |

The geometry values in most checked files are X minimum, wire Y minimum,
X maximum, wire Y maximum, final X and final wire Y, all in 0.1 mm.
Wire Y increases upward. The five `-me` exports swap the two Y extent
slots but keep the same final Y convention. The native EPCwin files
store final-X header values that differ from the summed motion and
one BasePac sample differs by 1 unit in both X extents. Keep these
stored values on geometry-preserving edits. On new work derived from
a profile with exact extents and endpoint, update the cached values
along with the record count when the geometry changes.

## Thread blocks

The first two bytes are `02 00`, followed by the slot ID and RGB in byte
order. Slot 0 occurs in all original thread tables, with a producer-specific
RGB value. Slots 1 onward carry the design palette. Preserve explicitly
unused or reserved slots on replay. The observed legacy `-me` outputs
have slots 0–15. Wilcom can emit a variable number of blocks and some
manufacturer files carry all slots 0–32. [Wilcom's 32-needle export setting](https://help.wilcom.com/portal/en/kb/wilcom-international/embroiderystudio/general/how-to/articles/when-exporting-to-machine-file-format-z00-zsk-colors-are-not-correct).

The text after RGB starts at offset 6. The checked files put a thread
name or product line in 15 bytes, a catalog entry at 21, and, in several
EPCwin files, a weight-like number at 29. The name and catalog text are
space-padded. Several files use the first eight catalog bytes followed
by that second text field. For edits, preserve any additional text,
the two bytes at offsets 51–52 and the 20-byte final padding.
Thread RGB and thread descriptions can be changed independently of the
record stream. Slot numbers used by needle records must refer to the
corresponding palette entry.

## Machine records

The three-byte motion layout is control, unsigned X magnitude, unsigned
Y magnitude. In displayed coordinates, X is positive with bit `08`
clear and Y is negative with bit `04` clear. Set those bits to reverse
their respective signs. After removing the signs, control `00` sews
and `02` moves without sewing. Start the cursor at (0,0). A zero
distance sew record is valid.

The other checked records start with `20`. Interpret their second
and third bytes as a subtype and operand. They leave the cursor in place.

| Bytes | Observed meaning or role |
| --- | --- |
| `20 00 nn` | Select needle `nn`. Wilcom usually selects an initial needle explicitly. The five `-me` files start with movement and first select a needle at a change. |
| `20 02 nn` | Trim framing. It appears immediately before many needle changes and also occurs on its own before travel. Keep the operand: originals use both zero and nonzero values here, including values other than the latest selected needle. |
| `20 01 00` | Standalone operation in the manufacturer files with an insertion or appliqué sequence. The [manufacturer mask example](https://www.zsk.de/en/services/how-to-overview/embroider-facemasks/embroider-simple-facemasks.php) describes an explicit stop during the sequence. Preserve the exact operation on template edits. |
| `20 0C 00` | First operation in the BasePac `MOM.Z00` sample, before its initial needle selection. Preserve it. |
| `20 FF 00` | End of file. Include it in the record count. |

The two current readers, pyembroidery 1.5.1 and the managed reader,
map all `20` subtypes except the terminator to needle selection.
Treat subtype and operand as separate data when implementing authoring.
Pyembroidery skips only the first leading block. For a stitch-only
comparison, give it the design block and record stream. The managed
reader reads the original multiblock layout and the RGB bytes of slots
1 and up.

## Authoring vectors

- All 18 checked files replay byte for byte. They include the ten
  [EmbroidePy Z01 files](https://github.com/EmbroidePy/samples), the
  repository's `Star.Z01`, and seven supplier `Z00` files from the
  [ZSK mask samples](https://www.zsk.de/en/services/how-to-overview/embroider-facemasks/embroider-simple-facemasks.php),
  [Roll2Basket sample](https://www.zsk.de/en/accessories/roll-2-basket.php)
  and [chenille samples](https://parts.zsk.de/en/blog/Embroidery-Unlocked/Chenille-for-Dummies-All-About-Chenille-Embroidery).
  All 62,390 records are included in the header counts. In the ten paired
  DST files, the 88 color changes match the positions of `20 00` after
  the initial needle, and all ten final positions agree.
- For each template, replace the name at 22 with `TC Probe` padded to
  60 bytes. Change slot 1 to RGB `11 22 33`, the 15-byte name to
  `Probe thread` and the first eight catalog bytes to `T032`, with
  space padding. Add two `00 00 00` records before `20 FF 00` and
  increment the record count by two. The managed reader recovers all
  sew positions and the edited palette. The independent single-block
  check recovers the same sew positions for all 18 files.
- A separate 32-slot vector uses the design block and slots 0–32 from
  `00000281.z00`. For each `nn` from 1 through 32 write
  `20 00 nn 00 01 01 0C 01 01 20 02 nn`, then write `20 FF 00`.
  Record count is 129 and the six bounds and endpoint values are
  `0,0,1,1,0,0`. The managed reader returns 32 palette entries and
  64 sew positions alternating (1,-1) and (0,0). Its current control
  mapping returns each needle number twice.

Native machine tests are still needed for the rewrites and the new
32-slot stream. Additional metadata layouts, device and head controls,
the producer words, and the complete rules for cached geometry need
more evidence.

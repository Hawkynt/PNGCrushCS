# Toyota 10O, 00O, 100 and 101

Toyota 10O stores a stitch stream, optionally paired with a separate
00O file containing counts, geometry and thread information. Toyota
100 and 101 use a different stitch stream. The coordinate unit in the
checked files is 0.1 mm. The instructions below use Y increasing downward.
[Toyota 10O support in the Expert user manual](https://www.imachinegroup.com/pdf/Expert_users_manual.pdf#page=5).

## 10O stream

There is no fixed header. Records are three bytes, consisting of a
control, Y magnitude and X magnitude. Set bit `80` for the
checked profiles. Bit `20` makes X negative and bit `40` makes
displayed Y positive. With both bits clear, X is positive and
displayed Y is negative. The magnitude bytes hold up to 255.

| Control | Meaning |
| --- | --- |
| Low five bits `00` | Sew the relative move. |
| Low five bits `10` | Move without sewing. |
| `8A 00 00` | Optional first record. The Wilcom and `-me` samples have it. The five Premier+ samples start directly with motion. |
| `85 00 00` | Change color. |
| `81 00 00` | Trim. |
| `82 00 00` | Stop in the compatible readers. A native stop sample is still needed. |
| `87 00 00` | End of file. |

Preserve the producer's optional first record and exact movement
decomposition when replaying. The two magnitude bytes in the known
stationary controls are zero. All 18 checked original streams end
at the end record.

## 00O sidecar

Use the same file stem as the paired 10O stream. The 128-byte
header is followed by 43 bytes per thread entry and no trailer.
Header integers are little-endian. Preserve the neighboring
prefix bytes, which differ by producer.

| Offset | Type | Field |
| ---: | --- | --- |
| 0–62 | 63 bytes | Producer prefix. The checked Wilcom, `-me` and Star files use different text and padding. Preserve these bytes from the template. |
| 63 | Four i16 | In the ten EmbroidePy pairs, negative of minimum Y, negative of maximum Y, minimum X, and maximum X. The Star profile instead writes negative of minimum X, negative of maximum X, minimum Y, and maximum Y. |
| 71 | Two i16 | Final X and negative of final Y. |
| 75 | u32 | Number of 10O records, including the optional first record and terminal. |
| 79 | u8 | Number of thread entries, one for each color block, including the initial block. |
| 80–127 | 48 bytes | Zero in the checked originals. |

Within each 43-byte thread entry, offsets 0–1 hold producer
bytes, offsets 2–32 hold text, offsets 33–35 hold RGB, and
offsets 36–42 are zero. Wilcom uses leading bytes `00 00` and
ASCII text such as `039 PES` padded with spaces. The `-me`
files use leading `CC CC` and a space-filled text field with
a final NUL. The two Star entries begin `00 00` and `00 01`,
with empty text and zero RGB. Preserve the profile's two-byte
prefix and tail on text or RGB edits. Rewrite the count fields
and geometry when the 10O stream changes. Keep the existing
header axis order.

The 10O stitch readers can work without a sidecar. A paired writer
should carry the sidecar separately so the thread colors and
catalog text can survive a conversion.

## 100 and 101 streams

There is no fixed header. Each record has four bytes: control,
reserved byte, X, and wire Y. The reserved byte is zero in all
checked records. Interpret each axis byte 00–80 as nonnegative
0 through 128. Interpret 81–FF as -1 through -127 using negative
of (byte minus 128). Negate wire Y for display. Thus `80` is
positive 128 in a packed axis and the negative limit is -127.

| Operation | Star 100 | Checked `-me` 101 |
| --- | --- | --- |
| Sew | `61`. | Low five bits 1. Observed bytes `81`, `A1`, `C1` and `E1`. |
| Travel | `01` and `03`. | `83`. All five samples begin with a zero-motion `83` record. |
| Trim | The only independently identified control other than motion and end is the color change below. | Stationary `82`. It occurs just before each color change and two additional times in the scene design. |
| Color change | Stationary `04`. | Stationary `84`. |
| End | `1F 00 00 00` at EOF. | `1F 00 00 00`, followed by two zero padding bytes. |

Keep the high bits of the `101` controls on template edits. Their
producer meanings are open. Decode the low command bits to recover
the motion verified by the paired 10O streams. The current managed
and pyembroidery 100 readers specialize `61`, treat other odd
controls as travel, and map even controls to color changes. Their
compatible output therefore has extra travel events at `1F` and
misclassifies sew and trim controls in the checked 101 files. The
managed reader rejects all five 101 streams because its command
projection contains no sew events.

## Verification

- All 18 original 10O streams and eleven 00O sidecars replay
  byte for byte. All eleven sidecar counts, endpoints and bounds
  agree with the decoded companion using the indicated axis
  order. The 97 comparable RGB entries agree with matching
  ZSK TC assignments. The `spiralbox-me` ZSK file has no slot 16.
  Sources are the [EmbroidePy samples](https://github.com/EmbroidePy/samples)
  and the [Embroidermodder sample corpus](https://github.com/Embroidermodder/website/tree/main/manual/samples).
- Inserting `F0 1D 11` after the optional 10O prologue shifts
  each subsequent position by (-17,29). Write the matching
  sidecar geometry and increment its record count. Changing its
  first RGB to `11 22 33` and the Wilcom catalog text to
  `2406 PES` preserves all other entries. Both stitch readers
  recover every translated event, and all eleven sidecars retain
  their verified layout.
- All five original 101 streams reproduce the 298 sew positions
  and 44 color positions in their paired 10O files, along with
  the two standalone trims and five endpoints. Star 100 agrees
  with its paired 10O on the single color-change position and
  the endpoint. The two Star stitch streams use different sew
  counts.
- Prefix Star 100 with `03 00 91 9D`. For 101 place
  `83 00 91 9D` after the initial zero move. Both operations
  translate the later path by (-17,29). Keep the original
  terminators and padding. The native wire projection preserves
  every relative record. Both readers recover the translated Star
  100 event sequence. The paired 10O sequence verifies the 101
  sew and color projection independently.
- A separate 100 limit vector uses `61 00 80 FF 61 00 FF 80
  61 00 00 01 61 00 81 00 1F 00 00 00`. Both readers return
  sew points (128,127), (1,-1), (1,-2) and (0,-2).

Native acceptance, other 00O prefix fields, and the semantics of
additional controls and upper bits need further samples.

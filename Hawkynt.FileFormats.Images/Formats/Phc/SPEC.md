# Brother PHC embroidery

Issue #1095. PHC wraps Brother machine data with palette and monochrome
preview records. The native `#PHC0012` saved by the NV800E uses groups
of individually bounded stitch sections. The earlier single-section
reader layout and the multi-section NV800E layout need distinct entry
points. PHC embroidery is identified by its `#PHC` signature, also
when the extension is shared with PhotoChrome.

## NV800E header and previews

All multi-byte lengths and dimensions in this section are little-endian.
Observed values come from the two native machine saves published in
[PyStitch issue 68](https://github.com/inkstitch/pystitch/issues/68).

| Offset | Field |
| --- | --- |
| `0x00` | `#PHC0012` |
| `0x08` | 36 bytes of producer text, through the period at `0x2B` |
| `0x2C` | u32 total file size |
| `0x30` | A u16 offset relative to base 46. The first group starts at `u16[0x30] + 46` in the checked files. The following two bytes are zero. |
| `0x48` | u16 preview width, 48 |
| `0x4A` | u16 preview height, 38 |
| `0x4C` | u8 preview row stride, 6 |
| `0x4D` | u16 number of preview and palette entries |
| `0x4F` | One Brother PEC chart index per entry, followed by the same number of 228-byte monochrome previews |
| After the previews | Opaque bytes up to the first group |

In both files the base 46 is the byte value of the period at `0x2B`.
Keep it for this profile instead of assigning that byte a new value.
Both files have chart index 20 in every primary palette entry.
The two samples have 8 and 31 entries, which also equal their
stitch-section counts. Each bitmap is stored in rows using the
PEC graphic convention, with the leftmost pixel in bit 0. Keep
the slot order and producer bytes between the graphics area and
the first design group.

## Groups and stitch sections

A group begins with a u16 value of 45 and a 45-byte primary
descriptor. The u32 at group offset 4 includes the primary
descriptor and every secondary section in the group. Preserve
the remaining primary bytes, including the saved design extents
and position data. End the last group at the full file length.

A group has one or more secondary sections. Each starts with
a u32 value of 122 and a 122-byte descriptor. The u32 at the
start of the descriptor, section offset 4, is the entire
secondary section length including its length fields, stitch
header, stream and tail. The next u32 in the descriptor is
16 or 17 in the checked sections. Preserve that value and the
remaining section metadata.

The stitch header starts 126 bytes from the secondary section start.
Its first u16 is 12. Ten bytes into the stitch header, the checked
one-thread sections have `01 14`, a count of 1 and chart index 20.
The u24 at offset 12 gives the distance from the byte after that field
to the first byte of the end marker. Five bytes follow the length
before the dimension header at offset 20.

| Dimension header at offset 20 | Bytes through the dimension fields and trailing constants | First stitch offset from stitch header |
| --- | --- | ---: |
| Compact | u8 width, u8 height, then `C0 00 E0 01` | 26 |
| `F0` | Marker, u16 width, u16 height, then `C0 00 E0 01` | 29 |
| `F1` | Marker, u16 width, u16 height, eight auxiliary bytes, then `C0 00 E0 01` | 37 |

In the two `F1` examples the first six auxiliary bytes are zero
and the last u16 is 40 or 10. Retain the full bytes. The exact
relationship between the dimensions, shape and placement
metadata remains open.

The section tail at the end offset is `FF 00 00 00 00`. The next
primary descriptor, secondary section or end of file begins
immediately after these five bytes. Use the lengths to identify
section boundaries. A byte pair `FF 00` also occurs inside some
section payloads, and by itself cannot locate the next descriptor.

A structural rewrite can replace a preview in its original slot,
or edit one existing stitch section without touching any other
section. If a replacement changes the encoded stream size, update
the u24 distance, the containing secondary section and primary
group lengths, and the total file size. Keep the primary and
secondary descriptors for this profile. Geometry edits that need
new placement or bounds fields require their own verification.
No other size fields changed in the length-changing acceptance vectors.

### Acceptance vectors

- `EM000002.PHC` has 6505 bytes, 2 groups and 8 sections, of which
  five use the compact form and three use `F0`. Its group lengths
  are 2345 and 2111.
- `EM000007.PHC` has 18249 bytes, 6 groups and 31 sections. It uses
  13 compact headers, 16 `F0` headers and 2 `F1` headers. The
  six group lengths are 2565, 2075, 1977, 1877, 1529 and 749.
- Both original containers reserialize exactly. In separate
  edit vectors, toggle bit 0 of the first preview byte and insert
  `00 00` immediately before the final `FF` of one section. The
  five vectors exercise every observed header mode across the
  two files. The independent bounded PEC reader retains the
  existing decoded positions and adds one zero-motion sew record
  at the end of the selected section. All other section streams
  are byte-identical. Pyembroidery recovers the changed preview
  byte and the other 227 bytes unchanged.

The section streams use PEC-style coordinate encodings. `E0 00`
and `E0 01` occur as paired controls in parts of both native files.
Interpreting them as normal two-byte PEC coordinate prefixes
gives implausible extents. Their machine behavior and the full
section-to-design transform remain open. The bounded PEC vector
checks the preserved bytes and added record. Complete NV800E
geometry and machine acceptance need an independent native oracle.

## Single-section reader profile

Pyembroidery 1.5.1 provides a compatible MIT reader for the
single-section layout. Read the thread list from `0x4D`, followed
by one Brother chart index per thread. Start the length walk at
`u16[0x30] + u8[0x2B]`. Skip a u16 length and that many bytes,
then a u32 length and that many bytes, then ten bytes. Read one
secondary color byte N. The stitch stream begins after that byte
and another `N + 0x1D` bytes. A repeated color block can represent
a stop. See the [PHB stitch controls](../Phb/SPEC.md#pec-stitch-stream)
and the existing synthetic PHC fixture.

The repository's earlier synthetic fixture reproduces the
Pyembroidery single-section read. Embroidermodder's `Star.phc`
does not supply a valid native reference for this walk. Keep the
single-section behavior for files that match it, and select the
NV800E group grammar when the native lengths and blocks match.

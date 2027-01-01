# Wilcom EMB previews and summary metadata

This profile edits the preview streams and the OLE summary of an
existing EMB design. The fifteen checked originals cover the Wilcom
`e1`, `e15`, `e18`, `e2` and `e2006` export labels and four designs
with the unsuffixed exporter label. [EmbroidePy samples](https://github.com/EmbroidePy/samples).

## Compound storage

The checked files are MS-CFB major version 3, with 512-byte sectors,
64-byte mini sectors and a 4,096-byte mini-stream cutoff. All seven
streams live directly under the root entry. The root class ID is
zero. Preserve the root class ID, flags and timestamps. Copy the full
names and original contents of all streams outside the edited fields.
Rebuild the directory and applicable sector chains for changed
stream sizes. [Microsoft Compound File Binary format](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-cfb/).

| Root stream | Contents in this profile |
| --- | --- |
| `DESIGN_ICON` | Length-prefixed zlib stream containing the indexed BMP preview. |
| `TRUEVIEW_ICON` | Length-prefixed zlib stream containing the JPEG preview. |
| `\x05SummaryInformation` | Standard OLE property set. `\x05` denotes one literal control byte in the stream name. |
| `\x05WilcomDesignInformationDDD` | Application-specific stream carried through intact. |
| `AUX_INFO` | Application-specific stream carried through intact. |
| `Contents` | Original contents stream carried through intact. |
| `DesignDocument` | Original design stream carried through intact. |

Use the MiniFAT for nonempty streams shorter than 4,096 bytes and
the regular FAT at or beyond that length. The scene original has
both previews in the MiniFAT. The other fourteen use the FAT for
`TRUEVIEW_ICON` and the MiniFAT for `DESIGN_ICON`. Either preview
may cross the cutoff after changing compression or image details.

## Preview stream authoring

Write the exact uncompressed image byte count as little-endian u32
and append a complete zlib-wrapped stream. No trailing bytes follow
the zlib stream in the checked originals. The BMP includes its file
header and is a 100 × 100, 8-bit indexed image with a 256-entry
palette. Each original BMP is 11,078 bytes before compression. The
JPEG begins at its SOI and ends at EOI. The originals all decode to
256 × 256 RGB. Keep those geometries for this profile. Preview
replacement changes what a viewer draws from the preview streams.
The design contents are carried through as supplied.

## Title and property set

`\x05SummaryInformation` is the standard `FMTID_SummaryInformation`
property set. The originals have one section at byte 48, code page
1252 (property ID 1) and a title (property ID 2) of type `VT_LPSTR`,
including a trailing NUL. The checked titles equal the corresponding
file stems, with the original exporter suffix when present.

For a variable-length edit in this profile, encode the new title in
the section's code page and append a NUL. Write `1E 00 00 00`, the
little-endian u32 string byte count including the NUL, then the string
and zero padding to a four-byte boundary. Replace the old typed
property and update the section byte length. Shift offsets of later
properties by the size change, relative to the start of the property
section. Preserve each unedited property value and unrelated stream
verbatim. [Microsoft SummaryInformation](https://learn.microsoft.com/windows/win32/stg/the-summary-information-property-set)
[Microsoft CodePageString](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-oleps/a4c32611-5b79-4965-8f50-50639c138e16).

## Verification

- Both original preview streams unwrap exactly in each of fifteen
  native files. The size field matches the complete inflated image,
  and the zlib stream reaches EOF without trailing bytes.
- For every original, replace both previews with a flat-color indexed
  BMP and RGB JPEG, then with detailed images of the same dimensions.
  The flat previews both land in the MiniFAT. The detailed previews
  both land in the FAT. The managed reader recovers the exact
  bytes of each replacement image and decodes each geometry.
- Set the title to `Palette proof • EMB 2026` using Windows-1252.
  OleFile reads the new title in all thirty reconstructed files and
  reports the same values for all other OLE summary properties. All
  original unedited stream bytes, stream names and root metadata
  compare equal. [OleFile](https://github.com/decalage2/olefile).

This supports a compound-storage repack and preview or title edits.
Opening the modified design in a native Wilcom editor, generating new
design objects, and editing metadata in other design streams require
separate evidence.

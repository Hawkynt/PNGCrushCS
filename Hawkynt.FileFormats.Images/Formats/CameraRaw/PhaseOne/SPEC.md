# Phase One IIQ captures and EIP packages

Issue #602. An IIQ capture contains original sensor values, calibration and
an optional TIFF preview. An EIP wraps a capture and its settings in a ZIP
archive. The checked writer profiles cover IIQ raw modes 0, 3, 5, 6 and 8,
and Capture One's legacy dual-manifest EIP.

## IIQ directories and capture metadata

An outer classic TIFF can point to an ordinary preview and EXIF metadata.
The Phase One directory begins near the start of the file, at byte 8 in
the checked profile. All private directory offsets are relative to that
header. The first 12 bytes are the byte-order marker `IIII` or `MMMM`, a
32-bit value whose upper 24 bits are `0x526177` (the `Raw` signature), and
the offset of the directory. The checked value is `0x52617743`.
The physical bytes are `IIIICwaR` in little-endian files and
`MMMMRawC` in big-endian files.

```mermaid
flowchart LR
  A["TIFF header"] --> B["TIFF preview / EXIF IFDs"]
  A --> C["Phase One header at byte 8"]
  C --> D["Private tag directory"]
  D --> E["Calibration and camera metadata"]
  D --> F["Compressed row offsets"]
  D --> G["Sensor payload"]
  F --> G
```

The private directory starts with a 32-bit entry count and a second
32-bit word. Preserve the second word from an original, or use zero
for the verified minimal profile. Each 16-byte entry contains tag,
type, byte length, and value or offset, in that order. All four words
use the private header's byte order. The tag determines which values
are inline. Lengths count bytes, including any string terminator.
Keep unknown metadata and preview data when rewriting a capture.
Retain referenced private calibration blocks and rebuild their offsets
only when their pointer bases and extents are known.

| Tag | Domain and serialization |
| --- | --- |
| 0x100 | Inline orientation. Low two bits 0, 1, 2, 3 give LibRaw flip values 0, 6, 5, 3. |
| 0x102 | Back serial text. Preserve the original value and its model prefix. |
| 0x106, 0x226 | Optional camera color matrices. Nine binary32 values at each block offset. |
| 0x107 | White-balance multipliers. Three binary32 words in R, G, B order. |
| 0x108, 0x109 | Inline unrotated sensor width and height. |
| 0x10a–0x10d | Inline left margin, top margin, active width, active height. |
| 0x10e | Inline raw mode. |
| 0x10f | Raw sensor bytes. |
| 0x110 | Private calibration directory and its data. Preserve the block and its internal offsets. |
| 0x203, 0x204 | Software and system-type text. |
| 0x210, 0x211 | Inline sensor-temperature binary32 words. |
| 0x21c | One 32-bit row offset per sensor row, relative to the start of 0x10f. |
| 0x21d | Inline black level in the full 16-bit sample domain. |
| 0x222, 0x224 | Inline column and row of the calibration quadrant split. |
| 0x223, 0x225 | Two signed 16-bit corrections per row and per column, respectively. |
| 0x301 | Firmware/model string. A model suffix `-C`, `-H`, or `-M` identifies a Contax 645AF, Hasselblad H1/H2, or Mamiya 645 body in LibRaw. |
| 0x401 | Current aperture. Store the base-2 aperture value `2 × log2(f-number)`. |
| 0x403 | Current focal length. |
| 0x410, 0x412 | Camera-body and lens text. LibRaw treats a first byte of `ff` as absent. |
| 0x414, 0x415 | Aperture limits at the current focal length, in the same units as 0x401. |
| 0x416, 0x417 | Focal-length limits. LibRaw accepts the value below or equal to 1000. |

For the aperture and focal-length entries, type 4 uses an inline
binary32 bit pattern. Other supported numeric types use a referenced
value in that type's representation. These optional metadata field
interpretations are from LibRaw. Native serialization choices and the
camera's stored ordering of the two aperture limits remain open.

The minimal authoring profile uses a TIFF header with a zero IFD pointer
and the private directory immediately after its 12-byte header. Set
numeric entry type 4 and length 4, strings to type 1, and binary blocks
to type 4 with their actual byte lengths. The checked fixture includes
the 0x410 body string. LibRaw falls back to calibration metadata when
body and serial text are absent. An ordinary native-file rewrite keeps
the original outer IFDs, model-specific CFA, crop, profiles and camera
data. The CFA phase describes absolute sensor coordinates and changes
relative to the active raster if a crop origin is odd.

## Sensor payloads

| Mode | Profile | Stored and decoded sample domain |
| --- | --- | --- |
| 0 | Uncompressed | One private-header-order unsigned 16-bit word per photosite, in row order. |
| 3 | IIQ L | Lossless words in the 14-bit domain, presented as `sample << 2`. |
| 5 | IIQ S | Predicts stored code words. Values below 256 decode through the toe curve, then the result shifts left two. |
| 6 | IIQ Sv2 | Independent rows of 14-bit literals or predictive blocks. Decoded values scale by four. |
| 8 | IIQ L16 | Same row structure as L, with unsigned 16-bit output. |

Preserve already encoded RAW 1 and RAW 2 payloads and their accompanying
metadata as supplied. The IIQ-X and camera-specific native profiles
beyond this table require their own documented wire layouts.

For modes 3, 5, 6 and 8, write the compressed rows and their relative
offset table. The physical row order is independent of the order of
the entries in the table. The checked vectors store rows bottom to
top and point to each row in top-to-bottom sensor order. Each row has
an independent bit reservoir. Use 32-bit words with bits consumed
most significant first. For modes 3, 5 and 8, store the words in the
directory's byte order. Mode 6 always stores the words little-endian.
Zero-fill the final partial word. The checked files also append
eight zero bytes to the end of the sensor payload.

### IIQ L, S and L16

Reset an integer predictor for each column parity at the start of
each row. For each full group of eight photosites, choose a length
for the even columns and a length for the odd columns, in that order.
A control bit 1 keeps the preceding length for that parity. Its first
block must select lengths explicitly. A change emits the specified
number of zeros. If the count is under five, emit a 1 terminator.
Then emit one selector bit.

| Zeros | Selector 0 | Selector 1 |
| ---: | ---: | ---: |
| 1 | 8 | 7 |
| 2 | 6 | 9 |
| 3 | 11 | 10 |
| 4 | 5 | 12 |
| 5 | 14 | 13 |

Length 14 marks a 16-bit absolute word, replacing that parity's
predictor. Otherwise length n encodes the difference as
`difference + 2^(n−1) − 1` in n unsigned bits. Compute differences
against the previous stored-domain value of that parity. If the
chosen length cannot represent all differences for that parity in the
block, choose another length or use the absolute form. Encode the final
one through seven photosites as 16-bit literals without group controls.

Mode 5 applies `floor(f32(f32(sample*sample / f32(3.969)) + 0.5))`
for codes below 256 and leaves other codes as is, before scaling by four.
Here `f32` rounds to IEEE binary32. Preserve stored S codes when they are
available. Fresh authoring from full-range samples must account for the
lossy quantization and duplicate decoded values near the toe. Native
producer selection among equal codes or different quantizers remains open.

### IIQ Sv2

A row starts with a 16-bit word whose low three bits are the base width
(0–7). Initialize two predictor values and two modes to zero. A full
eight-sample group starts with one mode control for each parity,
even first. Use the following prefix codes.

| Prefix | Selected mode or relative change |
| --- | --- |
| `0000000`, `0000001`, `0000010`, `0000011` | 9, 8, 0, 7 respectively |
| `000010`, `000011` | 6, 5 respectively |
| `00010`, `00011` | 1, 4 respectively |
| `0010`, `0011` | 3, 2 respectively |
| `01`, `10`, `11` | Subtract one, retain, or add one to the prior mode |

After the two mode controls, write the correction prefix. Bit 1
selects extra width zero. Codes `000`, `001`, `010` and `011`
select extra widths one through four.

Mode 9 takes a 14-bit literal. Otherwise read base plus extra bits,
then update that parity's predictor by adding the unsigned payload
shifted left by `mode−extra`, and subtracting
`0xffff >> (17−base−mode)`. Predictor arithmetic uses 32-bit words
and shift counts reduced modulo 32. Interpret the resulting predictor
as a signed value for scaling by four and clipping to 0–65535.
For a canonical writer, choose representable differences within the
nonclipped range, or use mode 9 for arbitrary 14-bit samples. Start the
next group with the updated modes and predictors. A partial final group
uses one 14-bit literal per remaining photosite without group controls.

## Capture One EIP

Use an unencrypted ZIP with original member bytes, case-sensitive
paths, and all associated sidecars. Keep the original raw file data
intact when packaging. Update matching manifest references if paths move.
The checked legacy package contains `0.IIQ`, `manifest.xml`,
`manifest50.xml` and these two settings members.

| Manifest | Settings path |
| --- | --- |
| `manifest.xml` | `CaptureOne/Settings45/0.IIQ.cos` |
| `manifest50.xml` | `CaptureOne/Settings50/0.IIQ.cos` |

Both XML roots are `Manifest`. The `File` element contains `RawPath`
and `SettingsPath`, with the same raw path in both versions. The first
manifest has `Platform=0`, `Version=1`, `MinorVersion=2`, `Type=0`,
and empty `LCCs` and `ICCs` lists in `File`. The second manifest in the
reference has only `File`. Producer versions may use other matching
manifests and settings directories. Keep original manifest elements
and the contained Capture One settings, profiles, annotations and
adjustment data when rewriting. Native schema coverage for populated
profile lists and newer producers remains open.

The [Capture One EIP overview](https://support.captureone.com/hc/en-us/articles/360002478617-Enhanced-Image-Package-EIP-overview)
and [vendor package description](https://www.captureone.com/blog/eip-file-format-enhanced-image-package)
describe the relationship between the raw member and the adjustment,
lens calibration and color profile data. The [legacy CaptureOne.eip fixture](https://github.com/exiftool/exiftool/blob/a990b69be950be44677e70a216420584e1d13685/t/images/CaptureOne.eip)
has SHA-256 `59a14450db2be1cb200dc81ae9fb6be1cbeaa17ac2d1ade2c743b0972e6cdabc`.
Rebuilt store and Deflate packages preserved all five paths and payloads
exactly and passed ZIP CRC verification. ExifTool 13.70 recognized
both as EIP. Capture One application acceptance and verification of
new metadata and profile variants remain open.

## Acceptance vectors

[LibRaw 0.22.3](https://github.com/LibRaw/LibRaw/tree/0.22.3/src)
recovered all 7,800 words of each 100 × 78 test file, in both
directory byte orders. The fixture uses model `P 45`, camera body
`Fixture Body`, zero margins, black level 64 and WB (2,1,1.5).
Modes 0 and 8 use stored value `49000 + 61*y + 3*x`, mode 3 uses
`200 + 31*y + 3*x`, and mode 5 uses `17*y + 3*x`. The compressed
L/S/L16 rows select two absolute lengths for block zero, two
length-5 controls for block one, and reuse controls for the rest
before the four-literal tail. In mode 6 use base width 7, two mode-9
controls for block zero, and initial literals `200 + 19*y + 3*x`.
For the remaining full blocks, cycle through prefixes `0000010`, `10`,
`11` and `01`, applying the same control to both parities. Use correction
prefix `1` throughout and predictor payload `64 + ((x+y) mod 11)`.
The four tail literals are `1000 + 9*y + x`.

For the exact file digests below, the private entries appear in this
order as hexadecimal tags: `108 109 10a 10b 10c 10d 10e 21d 107 301 410`,
then `21c` for the compressed modes, then `10f`. Referenced values
start immediately after the directory and appear in entry order, each
padded to four bytes with zeros. Both strings include terminating NULs.
The TIFF and private header byte orders match. The uncompressed payload
has no added end padding. The separate Sv2 correction
vectors cover every initial and extra width. The L/L16
extended vectors cover all ten length-selector outcomes in both
directory byte orders.

| Mode | Little-endian file SHA-256 | Big-endian file SHA-256 | Little-endian decoded words SHA-256 |
| --- | --- | --- | --- |
| 0 | `e6e63a216c4e882dc6703710dd9c02f7db44c67d71a0474631536cf1b07d9cfa` | `af712c488d0302aed1bb13aa3255463d620c3c0d2120ba71b6c2576de37972c8` | `b412d813b1d062b2b17c0742defb129bb1fbe888c4abb931d07da498458e016d` |
| 3 | `358a3066488eb0eeccaf9dc705b379ebe52d0055f93790d5974d946511f9e575` | `275d806eaf19c56bdf2a3784e6a9247e052f1737ed3edf6696aabe24eba10712` | `28f1ac6a0e461937ba61f209ee22a86443cdf523dfec08f8cbd37418b2036973` |
| 5 | `f93cf81977edf1d1d755218d8257e8fd5c9996164806cdc435ff7f3adf3c5fbd` | `312f52f65a412b37ccfc5269de76181029ecdd84163b0a384785bd7700abb7a4` | `7011416086dcb2f5b63c082e70ecad9f42d23aa43a6f6d8ffe74c62fd8335717` |
| 6 | `a29e7c46346b6982169df12b2bd5eee82ee1ece23f7738422bfcbbd6f78a0994` | `7f1b160bba1678820baed914ebec18b3a1c0a80f8dc8344cd6f25b453eda7051` | `1dd7720dd4fed8f52519a4bd8aea3fcdb87d2eba7b99a1ccbaabe436994b2751` |
| 8 | `9904d9213c7d5301d4f6ee2f42757af7d15caaab834e33f6849b94114daf78a3` | `20b5764428bd003ef2a4f0613af2b4c2f79c440fe37bcdeb904c18d8a118f41b` | `b412d813b1d062b2b17c0742defb129bb1fbe888c4abb931d07da498458e016d` |

Given a typed source plane and raw mode, writing and unpacking must agree
in every stored sample after the mode's stated scale or companding.
Changing a row's physical placement or file byte order must preserve
the decoded raster. Given an EIP and its associated settings, repacking
must preserve the raw file and sidecar bytes and all manifest relationships.

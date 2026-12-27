# GIPL — Guy's Image Processing Lab volume (`.gipl`, `.gipl.gz`)

Issue #720. Read and write. A fixed 256-byte big-endian header followed by the voxels. ITK, MITK, 3D Slicer
and IRTK read it.

## Provenance

- **Rung 1, converted:** ITK `Modules/IO/GIPL/src/itkGiplImageIO.cxx` (Apache-2.0, NumFOCUS). Header field
  offsets, the type codes ITK handles, both magic numbers, the "missing axis" rule and the text ITK writes into
  the patient field. See `THIRD-PARTY-NOTICE.ITK.txt`.
- **Rung 4:** IRTK `irtkGIPL.h` (doxygen at doc.ic.ac.uk). Its type table agrees with ITK's and adds the vector
  (66–69) and complex (144, 160, 192, 193) codes and the extended magic `815`, none of which it describes.
- No standalone specification was found.
- **Oracle:** SimpleITK 2.6.0 (ITK 5.4). `Tests/.../Gipl/Fixtures/expected.tsv` holds what it reads.

## Header

| Offset | Type | Field |
| --- | --- | --- |
| 0 | u16[4] | sizes along x, y, z, t; 0 is a missing axis (read as 1) |
| 8 | u16 | image type (below) |
| 10 | f32[4] | voxel sizes in mm |
| 26 | char[80] | patient / text field (ITK writes `No Patient Information`) |
| 106 | f32[20] | matrix |
| 186 | u8 | orientation flag (9 axial, 10 coronal, 11 sagittal, …) |
| 187 | u8 | flag 2 |
| 188 | f64 | minimum voxel value |
| 196 | f64 | maximum voxel value |
| 204 | f64[4] | origin along x, y, z, t |
| 236 | f32 | pixel value offset |
| 240 | f32 | pixel value calibration |
| 244 | f32 | inter-slice gap |
| 248 | f32 | user defined |
| 252 | u32 | magic `0xEFFFE9B0` (ITK writes this one) or `0x2AE389B8` |

Everything is big-endian. The voxels follow at 256: x fastest, then y, z, t, each big-endian.

## Image types

| Code | Type | Here |
| --- | --- | --- |
| 1 | binary | one byte a voxel, 0 or 1, as ITK reads it |
| 7 | char | signed byte |
| 8 | uchar | unsigned byte |
| 15 | short | signed 16-bit |
| 16 | ushort | unsigned 16-bit |
| 31 | uint | unsigned 32-bit |
| 32 | int | signed 32-bit |
| 64 | float | IEEE single |
| 65 | double | IEEE double |
| 66–69 | 3-D vectors | refused: no layout described, ITK refuses them |
| 144, 160, 192, 193 | complex short/int/float/double | refused: no layout described, ITK refuses them |

Magic `815` ("extended header") is refused for the same reason.

## Gzip

`.gipl.gz` is the whole file under gzip (ITK reads it with `gzopen`). Detection unpacks the first 256 bytes.
The reader unpacks no more than the header says plus 16 MiB of trailer.

## Mapping to pictures

Every z-slice of every frame is a page of `IMultiImageFileFormat`, the first frame's slices first. Unsigned
bytes and words are shown as they are; other whole numbers too where the whole volume lies in 0–65535;
everything else is spread over 16 bits between the volume's lowest and highest value, and the type and range
go along as `GIPL.DataType` / `GIPL.Lowest` / `GIPL.Highest` text entries so that a PNG brings the numbers
back. A binary mask is shown black and white.

Writing from a picture: 8 bits become `uchar`, more `ushort`, floating-point samples `float`; a picture that
came from a GIPL volume gets its type back. Writing a `GiplFile` keeps every header field byte for byte.

## Verification

- SimpleITK reads every fixture and every volume the tests write with the same sizes, type, voxels, spacing
  and origin (`expected.tsv`).
- ITK 5.4 fails on 32-bit whole numbers ("Pixel Type Unknown"), so `int.gipl` and `uint.gipl` are laid out with
  numpy and checked against the numbers that went in.

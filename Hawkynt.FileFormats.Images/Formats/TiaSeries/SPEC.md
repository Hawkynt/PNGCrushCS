# TIA series (.ser)

FEI/Thermo Fisher TIA (ES Vision, Emispec) series files. Fields follow the
[FEI Series Data format](https://personal.ntu.edu.sg/cbb/info/TIAformat/TIAseriesformat.pdf)
and [Dr Chris Boothroyd's Emispec notes](https://personal.ntu.edu.sg/cbb/info/TIAformat/index.html).
All numbers are little-endian.

## Header (offset 0)

| Offset | Size | Name | Use |
|---|---|---|---|
| 0 | 2 | ByteOrder | 0x4949 'II' |
| 2 | 2 | SeriesID | 0x0197 |
| 4 | 2 | SeriesVersion | 0x0210 (4-byte offsets) or 0x0220 (8-byte offsets) |
| 6 | 4 | DataTypeID | 0x4120 1-D elements, 0x4122 2-D elements |
| 10 | 4 | TagTypeID | 0x4152 time, 0x4142 time and position |
| 14 | 4 | TotalNumberElements | product of the dimension sizes |
| 18 | 4 | ValidNumberElements | elements written |
| 22 | 4/8 | OffsetArrayOffset | where the data offset array starts |
| 26/30 | 4 | NumberDimensions | scan dimensions |

## Dimension array (offset 30/34)

Per dimension: DimensionSize (4), CalibrationOffset (8, float), CalibrationDelta (8, float),
CalibrationElement (4), DescriptionLength (4), Description, UnitsLength (4), Units.

## Offset arrays

At OffsetArrayOffset: TotalNumberElements data offsets, then TotalNumberElements tag offsets,
4 or 8 bytes each.

## Elements

1-D: CalibrationOffset (8), CalibrationDelta (8), CalibrationElement (4), DataType (2),
ArrayLength (4), data. 2-D: the calibration for X (20 bytes) and Y (20 bytes), DataType (2),
ArraySizeX (4), ArraySizeY (4), data.

| DataType | Sample |
|---|---|
| 1, 2, 3 | unsigned 1, 2, 4-byte integer |
| 4, 5, 6 | signed 1, 2, 4-byte integer |
| 7, 8 | 4, 8-byte float |
| 9, 10 | 8, 16-byte complex (two floats) |

Rows of a 2-D element are stored bottom first: ncempy and RosettaSciIO both flip them.

## Tags

TagTypeID read as a 4-byte word (the "two undocumented bytes" are its upper half, as ncempy reads
it), Time (4, seconds since 1970), then for 0x4142 PositionX and PositionY (8 bytes each). A tag
whose ID differs from the header's is ignored, as ncempy does.

## .emi

Undocumented binary with an `<ObjectInfo>` XML block; `name.emi` sits beside `name_1.ser`.
The block is kept as text, as ncempy reads it.

## Structured writing profile

The series dimensions describe acquisition indices. Their sizes multiply to
`TotalNumberElements`. The element shape describes the individual array at an
index and is independent of the series dimensions. Preserve the order of the
original index tables. When building a line scan or area scan from coordinates,
dimension 0 varies fastest. For each calibration, the coordinate at index `i`
is `CalibrationOffset + (i - CalibrationElement) × CalibrationDelta`.
Preserve both the reference index and reference value. For fresh interoperable
strings, use ASCII descriptions and units with byte counts and no terminators.
For byte-preserving remuxing retain the original string bytes and lengths.

Write `0x0210` for the TIA pre-4.7.3 profile and `0x0220` for the 4.7.3-and-later
profile. `0x0210` has signed 32-bit offset limits in reference readers. Use
`0x0220` when an offset exceeds `0x7fffffff`. Both table widths apply to the
header's `OffsetArrayOffset` and every data and tag offset. Offsets are
absolute. For a fresh file, place both tables immediately after the dimension
records and write each data element immediately followed by its tag. This
interleaved order matches native samples and RosettaSciIO's reader.

For an interrupted acquisition, reserve `TotalNumberElements` distinct fields
in **each** table. Set `ValidNumberElements` to the count of written arrays.
The written arrays occupy the first valid entries in index order. Fresh files
can zero the unused entries. Keep unused-entry sentinels in a preservation
profile, including a next-data pointer at the end of one original interrupted
scan. A zero tag offset marks an unavailable tag for readers that consult
the table. Preserve a matching inline tag for every element in the profile
intended for RosettaSciIO. An independent tag that differs from the series
kind needs an explicitly selected representation.

Store calibrations and samples in their declared types. IEEE binary32 and
binary64 use the ordinary raw little-endian bits. Complex data interleaves
real and imaginary values for each sample. A lossless rewrite retains the
sign bits of floating zeros and the payload bits of NaNs. A 2-D raster
writes the bottom row first and columns from left to right. When rewriting
bytes supplied in original storage order, do not flip them again. A structured
writer can model sizes and sample types per element. A common-size, common-type
series is the verified interoperability profile below. The raster reader
currently exposes every valid element as a page and refuses mixed data types.

Write four bytes for the tag kind with a zero upper word, a signed 32-bit Unix
second count for ncempy compatibility, and the two binary64 coordinates
for `0x4142`. This matches the time representation observed in actual files.
Retain distinct values for per-element times and positions. The wire format
has no time-zone annotation. No byte alignment is needed between fresh
records. Preserve original bytes outside record extents on a lossless remux.

### Independent verification

RosettaSciIO 0.16.0 recovered every sample, calibration and tag from the
80 combinations of both versions, both element ranks, both tag kinds and
all ten sample types. [ncempy's reader at `8f4827ad`](https://github.com/ercius/openNCEM/blob/8f4827adb4c3f7965171ac4bb9f1c3881767cb38/ncempy/io/ser.py)
recovered the same tags and samples for types 2 through 10. Type 1 fails
in that reader because its NumPy dtype string starts with a space.
[RosettaSciIO TIA reader](https://github.com/hyperspy/rosettasciio/blob/v0.16.0/rsciio/tia/_api.py).

Build one dimension of size 2, calibration `(3.5, -0.25, 1)`, description
`scan` and units `m`. Write two elements. Element `i` uses X calibration
`(0.5+i, 0.125, 1)`. A rank-1 element has length 3. A rank-2 element has
width 3, height 2 and Y calibration `(-2-i, 0.25, 0)`. At visible sample
index `j`, start with `10 + 20*i + j`. For types 4 through 10 negate the
value at even `j`. For types 7 through 10 add `0.125`. For complex types
use that as the real part `r`, with imaginary part `-r-0.25`. Tag time is
`1700000000+i` and optional position is `(1.25+i, -2.5-i)`.

| Authored vector | Bytes | SHA-256 |
| --- | ---: | --- |
| `0x0210`, rank 1, time, type 1 | 157 | `e1690d352c0740a57e09ae6a9aac17dce92ca4f38d72648dda46bf8b3f9d6a8d` |
| `0x0220`, rank 2, time and position, type 10 | 443 | `8a310c355dcb42679488272a2178b249575f1de5f931527aab51ce6915b725b8` |
| `0x0220`, rank 2, time and position, type 7, three slots with two valid | 315 | `c5d6ee8e8fa5ab408efd53a2e90745d70a099ccbb757edc856798174cb9176cf` |

For the last vector use dimension size 3. The data offsets are `119, 217, 0`
and the tag offsets are `193, 291, 0`. RosettaSciIO reads the inline tags
correctly. ncempy reads only two data-table entries before reading the tag
table, so its first tag appears absent and its second tag gets the first tag's
values. Maintain the FEI table width in a native writer. For a wide-offset
vector use the same type-7 profile with two slots and put its first record at
`0x80000007`. Both readers accepted the sparse 2,147,483,851-byte file.

### Original series and companion metadata

Two original TIA acquisitions from the pinned openNCEM corpus were rebuilt
with their original dimensions, offsets, samples, tags and trailing bytes.
In the five-image example, the data and tag tables each have 100 entries.
The first five data offsets start at byte 868 and their tags sit directly
after each image. In the single-image example, 3,962 trailing zero bytes
pad the file to a 4-KiB boundary. Retain the padding when copying that file.

| Corpus artifact | Repacked or preserved SHA-256 |
| --- | --- |
| [01_Si110_5images_1.ser](https://github.com/ercius/openNCEM/blob/8f4827adb4c3f7965171ac4bb9f1c3881767cb38/ncempy/data/01_Si110_5images_1.ser) | `84fd52e199b86a95a7aee6442f2b7888d5e2aab261cb56c62a1c1c6b0081cec1` |
| [16_STOimage_1.ser](https://github.com/ercius/openNCEM/blob/8f4827adb4c3f7965171ac4bb9f1c3881767cb38/ncempy/data/16_STOimage_1.ser) | `fff04a8cea794061b371c264ec9a65b5efde01d358415c4f782d77fe6c6f67dd` |
| [01_Si110_5images.emi](https://github.com/ercius/openNCEM/blob/8f4827adb4c3f7965171ac4bb9f1c3881767cb38/ncempy/data/01_Si110_5images.emi) | `da6054196437aecbc937bb36886e710aceaab9f08317ab63d8f3623175eab41e` |

The byte-preserved EMI returned all 51 of the original microscope, detector
and acquisition metadata fields when reopened next to the reconstructed
series. Retain the full sidecar and its filename relationships for that
profile. New EMI documents and edits to settings tied to its binary objects
need a native TIA export and an independently verified layout.

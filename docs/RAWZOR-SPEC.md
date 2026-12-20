# Rawzor RWZ header and metadata specification

Issue [#615](https://github.com/Hawkynt/PNGCrushCS/issues/615) tracks the reader
and writer. A complete RWZ decode restores the original camera RAW file byte
for byte, including its original file structure, sensor storage and metadata.
That file can then enter the existing camera-RAW reader. The RWZ writer takes
an original RAW file as its input to the reversible archive operation.
[Rawzor product information](https://rawzor.com/rawzor/).

## Reference implementation

The [public SDK archive](https://www.squeezechart.com/sdk.7z), linked from the
[XnView discussion](https://newsgroup.xnview.com/viewtopic.php?t=36150), contains
vendor libraries for Linux, Windows and macOS and C headers for the five
public entry points. The archive is dated 2010-02-20 internally and has SHA-256
`a9e186d51ff60d34b7ebaa687d966a5161880c4c9467c263cb35d8d1769a9d52`.
`linux_x64/rwz_sdk.so` has SHA-256
`ecb5fa294b9d258ba9148d471f91294ebb899d4c2971d112da29930abba71b66`.
It runs on modern Linux and reports maximum required version 47. The API reads
the header, reconstructs the metadata, reconstructs metadata and thumbnail, or
decompresses the entire RAW. The archive has no public compression entry point.
No runnable original compressor or original compressed sample was found.
Use the SDK as an external oracle and [ExifTool's metadata reader](https://github.com/exiftool/exiftool/blob/master/lib/Image/ExifTool/Rawzor.pm)
to cross-check header parsing. REA and headless Ghidra established the three
section offsets in the original SDK's file-open and decode methods.

## Header

Integers are little-endian. The readable version is governed by the required
version field. The creator version records which tool produced the file.

| Offset | Bytes | Field |
| ---: | ---: | --- |
| 0 | 6 | ASCII `rawzor` |
| 6 | 2 | Required reader version in hundredths, e.g. 47 for 0.47 |
| 8 | 2 | Creator version in hundredths |
| 10 | 8 | Complete compressed file size |
| 18 | 8 | Size of the restored camera RAW file |
| 26 | 12 | Three unresolved 32-bit words. Synthetic metadata vectors use zero. |
| 38 | 8 | Absolute metadata section offset |
| 46 | 8 | Absolute sensor section offset |
| 54 | 8 | Absolute thumbnail section offset |

The SDK `m_rwz_check` returned 0 and the declared original size from a 46-byte
prefix with required version 47, even when the creator was 48. Required
version 48 returned 2, and a different signature returned 1. Header recognition
is independent of successful decoding and does not verify the declared file
extent. A complete reader must validate sections against the actual input.

## Metadata section

The metadata section begins with a 44-byte header followed immediately by a
bzip2 stream. The stream expands to the concatenation of three disjoint ranges
from the original file. End offsets are exclusive.

| Section offset | Bytes | Field |
| ---: | ---: | --- |
| 0 | 8 | End of first range, whose start is zero |
| 8 | 8 | Start of second range |
| 16 | 8 | End of second range |
| 24 | 8 | Start of third range, whose end is the original file size |
| 32 | 4 | Unresolved word. Synthetic metadata vectors use zero. |
| 36 | 4 | Expanded byte count |
| 40 | 4 | Size of the following bzip2 stream |

Require monotone offsets within the original size. The sum of the three range
lengths must equal the expanded byte count. For metadata-only extraction, the
two intervening ranges are zero-filled. Full decompression restores the
thumbnail and sensor data to their original offsets.

## Native metadata vectors

Use the [Canon EOS D30 CRW from RAW-Samples](https://www.rawsamples.ch/index.php/en/canon),
`RAW_CANON_D30_SRGB.CRW`, 3,120,810 bytes with SHA-256
`6a58e2cda297b370ac2a83945cf1adee14737f854e9b68970b7965fa4fd85667`.
Construct a version-47 envelope with metadata at offset 62 and both remaining
section offsets at the end of the file. Compress the concatenated ranges using
bzip2 level 9 and set the unused words to zero. The isolated native SDK's
`m_rwz_get_meta_only` returned 0 for each test.

| First end, second start, second end, third start | Expected native output |
| --- | --- |
| All four equal the source length | Exact original CRW bytes |
| 512, 544, 576, 608 | Exact original bytes except zero-filled ranges `[512,544)` and `[576,608)`. SHA-256 `e38a1c4fb869efa2f7bec1671c186d850445ee1a21cb2ad6c42fabd0c6101ce8`. |

Given an original-compressor RWZ, full decompression must reproduce its RAW
counterpart byte for byte. Given a newly encoded RWZ, the vendor SDK must
reproduce the exact input RAW bytes. The metadata vectors establish neither
sensor nor thumbnail encoding. Complete compatibility depends on defining
those streams for each supported camera representation and version dialect.

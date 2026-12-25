# Rawzor RWZ header, metadata and thumbnail specification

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
| 46 | 8 | Absolute thumbnail section offset |
| 54 | 8 | Absolute sensor section offset |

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

## Thumbnail and sensor dispatch

The version 0.47 Linux x64 SDK reads all three offsets in the shared
setup at ELF address `0x3a010`. Metadata-plus-thumbnail reconstruction
then uses the second offset, through `0x391e0`. The full decoder first
seeks to the third offset for sensor reconstruction, then uses the second
offset for the thumbnail, through `0x3a350`. The decoder identifies the
camera file from the reconstructed metadata and selects camera-specific
callbacks. Thumbnail handling depends on the detected image and on the
metadata surrounding the thumbnail.

The public D30 CRW contains a 133,194-byte JPEG at offset 2,983,166.
Build a version-47 envelope with a bzip2 stream covering the first 26 bytes
of the RAW plus its suffix from offset 3,116,360. Place the original JPEG
immediately after the metadata section and 133,194 bytes of `0xa5` after
the JPEG. With the second offset pointing to the JPEG and the third to
the sentinel, the SDK metadata-plus-thumbnail call returns 0. The output
range `[2983168,3116360)` matches the start of the supplied JPEG,
through 133,192 bytes. Swapping the two offsets puts the same count of
sentinel bytes in that range. The two bytes preceding the reconstructed
range are zero in both tests. These vectors distinguish the two offsets.
Exact reconstruction of the original JPEG marker boundary and the sensor
entropy stream is still unresolved.

The Canon CIFF compressed callback (ELF `0x1fd00`) and the unpacked
16-bit callback (`0x22c70`) initialize five independent residual models
through the same routine (`0x142b0`). In the unpacked path, four models
serve the camera's color-filter positions and the fifth serves samples in
the top and left margins. At each output row all five models advance their
row state. The callback restores samples in the camera file's original
packing and byte order. The Canon path re-emits Canon's block coding,
including the low-bit plane when signaled. Matching either path requires
the residual decoder as well as the original-camera repacker.

The shared symbol reader (`0x14500`) uses a context-adaptive Rice code.
Read a unary run of zero bits followed by one. For a run shorter than
the context's cutoff, append the context's `k` low bits to obtain
`(run << k) | low`. At the cutoff, read a fixed-width value and add one.
That width is the ceiling of the base-2 logarithm of the number of sample
values. Even unsigned results map to positive or zero signed residuals
by halving. Odd results map to `-(value + 1) / 2`. A context-dependent
inversion can alter the mapping at `k = 0`. The decoder combines the
residual with its prediction, wraps at the sample range, and updates the
context. Context selection, predictor initialization and run-mode
transitions are still required for a standalone decoder.

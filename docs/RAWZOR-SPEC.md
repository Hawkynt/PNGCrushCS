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
to cross-check header parsing.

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

## Compatibility with the 0.41 decoder

The [RawTherapee 2.4.1 release](https://rawtherapee.com/downloads/2.4.1/) from
2009-09-03 bundles older vendor Rawzor decoders as `RawTherapee241/rwz_sdk.so`
in both Linux archives. The x86-64 library's `rwz_sdk_get_max_version` returns
41. The version export of the x86 library also returns 41 in static analysis.
The runtime results below use the x86-64 library.

| Linux release | Archive SHA-256 | Bundled SDK SHA-256 |
| --- | --- | --- |
| x86-64 | `a658deb1f8132f16ceb11a16e439043e5c6ad2e8c616a3655a30ea56d1f333ba` | `53bf0205cfe8158bbe675704f8fb343b5a62e66a708aa33bf06f3edf92940d21` |
| x86 | `801538f01dd1fdf3cc541a7d4f1813af2190b714dc6f48b7ac0a44d179af09c5` | `662a83d59bb4679da8246f4550e4f852af44b59ce14dd1fb148c554bf70b65ba` |

For each possible 16-bit required version, pass the first 62 bytes of the
authored D30 archive to `m_rwz_check`. Keep the creator field at 47. The 0.41
decoder returns 0 and reports 3,120,810 bytes for values 0 through 41, and
returns 2 for values 42 through 65,535. The 0.47 decoder recognizes values
0 through 47 and returns 2 for values 48 through 65,535. REA with Ghidra
confirmed that the 0.41 header parser called from `m_rwz_check` compares
the required version as an unsigned 16-bit value against 42, its first
rejected value (Ghidra address `0x156520`). Historic release values and their
payloads require separate evidence.

For each complete vector below, start with the authored archive whose creator
and required fields both contain 47. Change only bytes 6–7 to `29 00` and
call the 0.41 decoder with a destination buffer the size of the original
RAW. All three public reconstruction calls must return 0. Compare the
metadata-only and metadata-plus-thumbnail buffers to the 0.47 decoder on
the unmodified archive. Compare full decompression to the original RAW
bytes, including metadata, previews and padding.

| Camera data | Vectors | Covered inputs |
| --- | ---: | --- |
| Canon CIFF | 21 | EOS D30, D60, 10D, 300D and Digital Rebel; PowerShot G1 through G6 where CIFF exists (G1, G2, G3, G5, G6), Pro1, Pro70, three Pro90 IS files, and S30, S40, S45, S50, S60 and S70 |
| Nikon D700 NEF | 12 | 12-bit and 14-bit uncompressed, lossless compressed and lossy compressed, plus six split-row vectors with splits at row 1 or 1422 and two explicit padding cases |
| Canon CR2 | 6 | [EOS 350D RAW, EOS 40D RAW and EOS 40D sRAW](RAWZOR-CR2.md#native-verification), each with both physical section orders |

All 39 archives gave identical partial reconstructions and restored the
complete input bytes. A subset of 11 archives from all three rows also
gave the same results with required versions 0 and 30. A writer may
advertise 41 for a verified profile. Preserve the actual creator version
and treat additional camera geometries and repacking rules as separate
extensions. The input archives were authored for these checks. Original
0.41 compressor output, other camera families and complete DNG
reconstruction remain unverified.

### Windows SDK comparison

The [Zoner Photo Studio 12 installer](https://download2.zoner.com/binary/zps12_en.exe)
build 12.0.1.12 includes `app/Program/rwz_sdk_s.dll`, a 32-bit Windows
decoder with a maximum required version of 41. The installer SHA-256 is
`6f9fb32630e2a3bad0115af8d9e1dfd68c819dbbd4a512169f76bc131d2646b2`.
The DLL SHA-256 is
`c4456ad865e1304c2a3188b52249337c144b31daa14754261dfe40acbd9115d8`.
Its version export returns 41 at RVA `0x34180`.

In offline Wine, run the public SDK example executable with this DLL and
the released Windows 0.47 DLL. Use the same three `m`, `t` and `d` modes
and version-field change as above. EOS D30 and PowerShot Pro70 CIFF, EOS
40D sRAW, and the 14-bit D700 NEF with a padded split at row 1422 give the
same metadata and thumbnail buffers in both DLLs and restore the complete
original RAW bytes. For an authored Leica M8 DNG envelope both Windows DLLs
can extract metadata and thumbnail but the example reports full
decompression failure. The Linux SDKs also return status 3 for full
decompression of this example, a Pentax K10D envelope and two synthetic
64 × 64 DNG envelopes. The result limits these particular envelopes. A
camera-specific DNG payload requires its own reference material.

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

Metadata-plus-thumbnail reconstruction uses the second offset. Full
decompression uses the third offset for sensor reconstruction and the second
for the thumbnail. The camera file is identified from the reconstructed
metadata, and the sensor coding depends on the camera. Thumbnail handling depends on the detected image and on the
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

Canon CIFF compressed files and unpacked 16-bit files are both coded with
five independent residual models. For unpacked files four models serve the camera's color-filter positions and the fifth serves samples in
the top and left margins. At each output row all five models advance their
row state. Samples are restored in the camera file's original
packing and byte order. Canon files get Canon's block coding back,
including the low-bit plane when signaled. Matching either requires the residual decoder as well as the original-camera repacker.

The symbols use a context-adaptive Rice code.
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

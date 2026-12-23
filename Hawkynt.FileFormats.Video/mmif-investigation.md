# Matrox MPEG-2 elementary I-frame-only video (MMIF)

Tracked by [#1454](https://github.com/Hawkynt/PNGCrushCS/issues/1454). **Codec status: not decoded or encoded.** This is an evidence boundary, not a claim that the bitstream has been reverse engineered.

## Evidence and limits

- [MultimediaWiki: MMIF](https://wiki.multimedia.cx/index.php/Matrox_MPEG-2_elementary_I-frame-only_video_stream) identifies the FourCC and explicitly requests a sample. Its suggestion of equivalence to MMES is a hypothesis.
- [MediaInfo RIFF codec identifiers](https://github.com/MediaArea/MediaInfoLib/blob/master/Source/Resource/Text/DataBase/CodecID_Video_Riff.csv) identify MMIF as Matrox MPEG I-frame. This is a label, not a description of a compressed frame or of the private format data.
- [MultimediaWiki: MMES](https://wiki.multimedia.cx/index.php/Matrox_MPEG-2_elementary_video_stream) describes a different tag, names digivcap.dll and links an MMES corpus. The [FFmpeg sample index](https://samples.ffmpeg.org/V-codecs/) includes MMES and M705, but no named MMIF corpus. Neither other tag is a substitute for an MMIF fixture.
- FFmpeg's [RIFF](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/riff.c) and [QuickTime](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/isom_tags.c) tag tables do not map MMIF. The RIFF table does map MMES and M701–M705 to MPEG-2. No licence-compatible MMIF-specific implementation was located (sourcing rung 1).
- [Matrox VFW software codecs](https://www.matrox.com/apps/video_drivers/pages/video/downloads/download/latest/?editingApplicationID=44&osID=6&productID=85) remain listed by the vendor. This provides a candidate proprietary behavioral oracle (rung 2), not proof that the listed release registers MMIF. No vendor binary was executed or copied.

## Additional vendor documentation

The 2014 Matrox VFW software codec package is documented in [Using the Matrox VFW Software Codecs](https://ftp.matrox.com/pub/video/doc/Using%20the%20Matrox%20VFW%20Software%20Codecs.pdf), especially the license on page 3 and the MPEG-2 I-frame configuration on page 14 (PDF page numbers). The indexed text of the manual establishes these facts about the vendor's broader codec family:

- SD and HD intra-frame options, including variants with alpha;
- selectable intra DC precision, frame-based DCT, regular or alternate coefficient scan, and standard MPEG-2 or Matrox-specific rounding.

The manual does not establish which FourCC selects which layout, nor how the custom rounding or alpha is represented in MMIF. The [MediaInfo RIFF identifier table](https://github.com/MediaArea/MediaInfoLib/blob/master/Source/Resource/Text/DataBase/CodecID_Video_Riff.csv) additionally labels MMIF YUV 4:2:0; this is catalog metadata, not proof that all MMIF streams have that sampling.

The vendor license describes restricted object-code use and prohibits reverse engineering. Do not copy, redistribute or decompile the package; obtain appropriate permission for any oracle work and use legitimately generated files and observable output. The vendor settings alone are insufficient to derive a compatible encoder or decoder.

The shared MPEG-2 decoder already accepts MMES. Its encoder emits progressive Main Profile I, P and B pictures, so relabelling that encoder MMIF would not even satisfy the advertised intra-only constraint. The MMIF packet framing, private header semantics, supported profiles, pixel layouts, alpha, field coding and rounding are unestablished. Do not register an alias or invent these fields.

## The 2014 vendor package does not know MMIF (checked 2026-12-18)

The Matrox download page lists one release, VFW software codecs 2.0.0.11381 (2014-02-25); its own
download link sits behind a browser challenge, so the installer was taken from the
[free-codecs.com mirror](https://www.free-codecs.com/matrox_codecs_download.htm) (`vfwcodecs_20.exe`,
20,615,952 bytes, SHA-256 `03e5b0de9f2dcac1b5dd419077a6e888e285969e2ae93d74e287a02bc5b13160`) and
unpacked without being run. Its 32-bit codec set is fourteen `mvcVfw*.dll` drivers. A byte search of
every driver and support library for four-character codes finds:

| Driver | Codes it carries |
| --- | --- |
| `mvcVfwMpeg2.dll` (MPEG-2 I-frame, SD) | `MMES` |
| `mvcVfwMpeg2HD.dll` (MPEG-2 I-frame, HD) | `M701` |
| `mvcVfwMpeg2HDOffLine.dll` | `M702` |
| `mvcVfwMpeg2HDV.dll` | `M703` |
| `mvcVfwMpeg2Alpha.dll` / `mvcVfwMpeg2AlphaHD.dll` | `M704` / `M705` |
| `mvdClipAVI.dll` (AVI clip reader) | `MMES`, `M701`–`M705` |

`MMIF` occurs in none of them. The vendor's own current MPEG-2 I-frame codec for SD therefore writes
`MMES`, the tag FFmpeg and the in-tree MPEG-2 decoder already read, and `MMIF` belongs to some older
Matrox product. The DigiSuite downloads still on `ftp.matrox.com` (releases 3.0 to 7.1) were looked
through as well: the packages fetched (`vic_*` Video Clipboard installers, `mdd*`/`UnifiedDrivers`
display drivers) carry no `MMIF`, `MMES` or `M70x` code.

The 2014 drivers cannot serve as a black-box oracle in the approved Wine host either: once the
Visual C++ 2010 runtime sits beside them, `mvcVfwMpeg2.dll` loads but opens an unregistered COM class
(`{4287435c-0465-49a2-a0b0-9b8b11571318}`) and answers ICM_GETINFO with an empty record. Running it
would need the installer's COM registration in the Wine prefix, which was not done.

So the gap is unchanged: no MMIF file and no decoder that claims MMIF. Mapping `MMIF` onto the
MPEG-2 decoder would still be a guess.

## Established container contract

Given an AVI video declaration with compression and handler MMIF, arbitrary trailing format bytes and opaque coded packets, when it is muxed and demuxed by the existing generic AVI implementation, then the FourCCs, complete strf bytes, packet payloads and index key-frame flags must be preserved. This is an AVI transport test with synthetic bytes, not a valid MMIF sample or an external oracle.

Given that same declaration, when the codec registry is asked to decode or encode it, then it must refuse by name until the codec contract is established. Container capability is not codec capability. No MOV sample-entry convention is asserted.

## Evidence required before codec implementation

1. Obtain or generate a redistributable AVI whose original handler and compression really are MMIF; record the source, software version, settings, SHA-256, full strf and packet boundaries. Do not retag an MMES or ordinary MPEG-2 file to make a fixture.
2. Use the vendor VFW decoder in a suitable Windows or Wine harness. Capture BGR24 frames with documented stride, orientation and color conversion settings; record the exact codec binary version and hashes. If the current vendor package does not register MMIF, locate the older matching driver.
3. Compare packet start codes and extensions against H.262, test independent I-picture access, field structure, private bytes, empty packets and malformed input. Determine whether an ordinary MPEG-2 decoder actually reconstructs the vendor's output within a measured tolerance.
4. Only then specify the exact supported MMIF subset, implement or reuse the shared MPEG engine, and compare decoding and writing against the vendor. An intra-only writer must emit independently decodable pictures and the verified container framing; vendor acceptance of its output must be tested separately.

Until those observations exist, neither a synthetic MPEG-2 round trip nor an AVI packet round trip establishes MMIF codec support. Keep the missing-formats entry and leave the codec unregistered.

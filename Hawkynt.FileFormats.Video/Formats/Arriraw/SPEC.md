# ARRIRAW container specification (#1555)

## Sources and scope

- [SMPTE RDD 30:2014](https://pub.smpte.org/pub/rdd30/rdd30-2014.pdf), sections 6.1 and 6.2: version-3 legacy ARI frame structure and 12-bit packed photosites.
- [SMPTE RDD 54:2022](https://pub.smpte.org/pub/rdd54/rdd54-2022.pdf), sections 7 and 8: MXF frame-wrapped packed and HDE picture essence and distinct 12-bit, reverse 12-bit, 13-bit and HDE coding labels.
- [SMPTE RDD 55:2022](https://pub.smpte.org/pub/rdd55/rdd55-2022.pdf): camera metadata in MXF, including dynamic system items and supplemental data.
- [SMPTE RDD 51:2020](https://pub.smpte.org/pub/rdd51/rdd51-2020.pdf): HDE bitstream decoding, not the legacy ARX file format.
- [ARRI sample footage](https://www.arri.com/en/learn/camera-systems/camera-sample-footage-reference-image): legacy ALEXA LF ARRIRAW and ARX, ALEXA Mini LF and ALEXA 35 MXF/ARRIRAW and MXF/HDE. One-frame MXF references are available. [ARRI Reference Tool](https://www.arri.com/en/software/postproduction-software/arri-reference-tool) is the independent oracle.

No complete reusable LGPL-compatible ARI/ARX packet demuxer was identified. [telemetry-parser (MIT or Apache-2.0)](https://github.com/AdrianEddy/telemetry-parser/blob/8b3a55035119cee6b805a2d6a2978e509c03454b/src/arri/mod.rs) and [LunaApp (MIT)](https://github.com/shakedex/LunaApp/blob/066023f88d1596f816ee45a311c3a7cda14f1c5f/crates/luna-formats/src/ari.rs) independently recognize legacy ARX headers with CDXA magic and a 4096-byte camera header. They read metadata only, not compressed packet boundaries. [MediaInfoLib (BSD-style)](https://github.com/MediaArea/MediaInfoLib/blob/61b07f5dbff847978dd61e3fc420d5f6f8830ed0/Source/MediaInfo/Image/File_ArriRaw.cpp) recognizes legacy ARI and counts frame files but does not parse the payload. No source code was copied. FFmpeg's MXF implementation does not name ARRIRAW. GPL-2.0-or-later TestDisk's ARI carver corroborates the magic, marker and header size but does not demux the file; no code is taken from it. Implement independently against the normative field definitions.

## Legacy frame behavior

A version-3 ARI frame starts with bytes 41 52 52 49 12 34 56 78. All integer metadata is little-endian. The root header is 4096 bytes; the image information starts at byte 16. The stored width and height are at bytes 20 and 24, its data-space identifier at 32, and its payload offset and byte count at 68 and 72. Data space 1 describes the 12-bit packing. The stored dimensions and byte count must agree; eight photosites occupy twelve bytes. A payload must lie wholly after the header and within the file. The optional lookup table may be before or after it; packet data excludes both metadata and lookup table.

Given a supported single frame, when demuxed, then expose one video stream, one independently decodable opaque packet and the original frame header. Expose white balance CCT, EI, project rate, master timecode and lens data when defined by the respective subheader length; unset values must not be interpreted as genuine metadata. Retain the entire header including unknown bytes, and preserve the non-image bytes separately from the opaque packet.

Given an explicitly selected numbered sequence, when opened, then order matching contiguous frame numbers, refuse gaps and incompatible geometry/rate, and report a count and relative frame timestamps. Read each frame on demand rather than loading the entire clip. The existing byte-array registry treats a single file as a single frame; sequence playback through that registry needs a separate file-backed integration.

Given a bad marker, unsupported version or unsupported data-space identifier, refuse by name. Given a truncated header, zero/overflowing geometry, inconsistent length or out-of-range data, refuse with InvalidDataException. Do not allocate based on untrusted dimensions.

## Bounded ARX direct-bitstream profile

The [ARRI Reference Tool](https://www.arri.com/en/software/postproduction-software/arri-reference-tool) documents ARX as using the legacy V3 metadata header. The two metadata readers cited above corroborate the distinct CDXA magic followed by the same four-byte marker. Neither establishes the actual compressed payload framing. The reader therefore accepts only a structurally verifiable direct-bitstream profile, not a claim that every camera ARX has this representation.

Given CDXA magic, version 3 and the supported legacy metadata layout, when the explicitly declared image interval contains exactly one RDD 51 version-1 HDE0 Bayer bitstream, then expose its bytes unchanged with AH12 and ARRIRAW HDE codec identity. Validate the 13-byte HDE header, four 10-byte plane descriptors (Bayer configuration, matching half-resolution plane geometry and 12-bit precision), and the sequence of row headers, indices, parity and lengths defined by RDD 51 sections 6.1–6.3. Require the exact declared interval to be consumed; row contents remain opaque and are not decoded. Do not locate HDE0 by scanning, assume the compressed size equals the uncompressed size, or silently truncate an interval. Unknown compression or plane layouts are refused by name, malformed bounds/row headers with InvalidDataException. This structural check does not establish that the encoded groups decode or that real ARX files use this interval representation.

Given an explicit numbered .arx sequence, enumerate only files sharing its extension, prefix and suffix width; reject a change of coding mode, dimensions or project rate. The generic registry recognizes either legacy signature and reports both extensions. A genuine ARX corpus and ART comparison are still required before general ARX support is claimed.

## MXF picture identification

Reuse the existing MXF reader. RDD 54 Table 2 assigns two frame-wrapped essence container ULs (060e2b34.0401010d.0d010301.02220100 for packed and 060e2b34.0401010d.0d010301.02220200 for HDE). Table 3 assigns five coding ULs with prefix 060e2b34.0401010d.04010201 and suffixes 02010101, 02010102, 02010103, 02010201 and 02010202. Map these respectively to internal codec tags AR12, AR1R, AR13, AH12 and AH13; keep the original coding UL in CodecId. Legacy ARI uses AR12 (RDD 30 is the ordinary packed mode). Do not assign a precision to an unknown coding label.

Given an MXF descriptor bearing one of these labels, when demuxed, then expose its photosite precision and original UL, one opaque packet per frame, and relative timestamps. Strip exactly ImageStartOffset (local tag 3213) bytes from each picture element's value, keep those bytes in ContainerPrivateData, and refuse an offset that consumes or overruns the packet. RDD 54 requires frame wrapping for both labels; neither denotes clip wrapping. Full RDD 55 metadata interpretation, MXF partition validation and conformant remapping are not implemented by label recognition alone.

## MXF supplemental camera state

RDD 55 Annex A defines frame-wrapped supplemental data (container UL 060e2b34.0401010d.0d010301.02260100). Annex B defines streaming data coding UL 060e2b34.0401010d.04030301.00000000. Expose such tracks as data, tagged SDAT; retain their complete payload bytes as packets. RDD 55 section 6.3.2 and Annex B describe a payload of universal KLV sets, not local tags. Multiple streams and repeated sets may be present in one edit unit.

Given a supplemental packet, enumerate its frame capture sets (Table 32, Groups Register UL 060e2b34.027f0101.0e170102.0e000000, wire key 060e2b34.02010101.0e170102.0e000000 per ST 336 universal-set coding) in stored order, preserving each set verbatim and the DataStreamID (Annex B). Read exposure time, averaged frames, exposure index, ND filter index, color temperature, tint, sensor sample rate, ND density and checksum using the fixed-width types in Table 33. Absent properties remain null; an explicitly undefined sensor rate of 0/0 is unknown. Refuse truncated KLVs, invalid BER lengths, wrong fixed field sizes and duplicate known properties, without guessing at boundaries. Skip unrecognized sets and properties during typed interpretation, without modifying the original packet. Required-field presence, other set types, static descriptors and full camera metadata conformance remain separate validation tasks.

## Explicit limitations and follow-up

RDD 30 reserves creation of ARRIRAW files for parties with ARRI agreements. Keep public ARI writing disabled. RDD 54 does not authorize creation of new non-camera essence; legitimate packet-copy MXF remapping requires RDD 54/55 metadata and partition support, not merely a generic MXF writer. Do not advertise a conformant ARRIRAW MXF muxer until that is implemented and independently tested.

RDD 51 does not specify ARX wrapping; non-direct layouts are explicitly unsupported and actual samples must establish the supported profile's applicability. HDE encoding and decoding are codec work (#1556); the 13-bit format is documented for MXF, not by the legacy RDD 30 header. Do not infer a 13-bit ARI layout from the MXF specification. Camera-specific sensor mode fields not defined in RDD 30 remain opaque.

## Acceptance evidence

Run original unit tests for field offsets, bounds, sequence ordering and packet identity. Acquire the vendor files above and capture ART metadata and packet boundaries; compare dimensions, WB, EI, timecode, 12/13-bit essence, and MXF timing/indexing. Use real ARX files to establish framing. Until then, unit fixtures alone do not establish interoperability, and no writer or viewer support is claimed.

### Observed ALEXA 35 MXF header (partial evidence)

The 13,006-byte [LunaApp ALEXA 35 header fixture](https://github.com/shakedex/LunaApp/blob/066023f88d1596f816ee45a311c3a7cda14f1c5f/crates/luna-formats/tests/fixtures/mxf/alexa35_arriraw_header.bin) (Git blob f46f0e0c72a3c91e14651b12cd4d0cbf11019900) contains the actual packed container UL at byte 124 and supplemental container UL at byte 156. The picture descriptor at byte 12275 declares 2048 × 1152, 24/1 edit rate, 40-byte ImageStartOffset, zero ImageEndOffset, and the 13-bit coding UL from RDD 54 table 3. The supplemental descriptor at byte 11643 declares the RDD 55 supplemental container and linked track ID 5. These captured field values corroborate the label constants and padding field; the fixture contains no complete camera picture packet, so it cannot establish demux or codec conformance. No binary data from this fixture is redistributed here.

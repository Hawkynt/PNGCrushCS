# Radius Studio Video (PGVV)

## Evidence and scope

- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Radius_Studio_Video): frame framing and shared chroma DC predictor.
- [Public corpus](https://samples.ffmpeg.org/V-codecs/PGVV-RadiusStudio/): airfone.mov and historical Radius components; the issue's original no-sample premise is obsolete.
- [NihAV](https://nihav.org/) (AGPL-3.0), [older PGVV decoder](https://github.com/Pheo/nihav/blob/main/nihav-misc/src/codecs/pgvv.rs), [refactored decoder](https://github.com/chiririll/nihav/blob/main/nihav-misc/src/codecs/pgvv.rs): behavioral references only (sourcing rung 2). The older implementation uses separate standard luma/chroma quantization tables; the refactored one appears to leave all selectors at zero. The older revision's separate tables are the ones the transcoder below uses; upstream NihAV never sets `qselect` and so dequantises chroma with the luma table, which disagrees.
- [`RadiusVVTranscoder.component` 1.0.1](https://samples.ffmpeg.org/V-codecs/PGVV-RadiusStudio/RadiusVVTranscoder101.zip) (Glenn Anderson, 2003-2006): a QuickTime transcoder that rewraps PGVV as Motion JPEG B without decoding it. Its i386 slice was read statically (rung 2; no code or identifiers carried over) and establishes: header version word at byte 8 (zero: 16-byte header, first length at byte 0; otherwise 32-byte header, first length at byte 20), second-field length at byte 4, second field at the header length plus the first length rounded up to 2048, multiplier at byte 11; quantisation tables built from the Annex K luminance and chrominance tables (zig-zag order) as `(entry * multiplier + 25) / 50` clamped to 1..255, luma components on the luminance table and **both chroma components on the chrominance table**; Annex K Huffman tables, luma AC/DC copied as they are, one chroma DC predictor shared by Cb and Cr and reset per field; 16x8 MCUs Y, Y, Cb, Cr. It declares two fields when the picture is taller than 288 lines, with the QuickTime `fiel` atom 2/1 (two fields, the first stored is the top field), each field coded at half the picture height rounded down; it adds a `gama` atom of 2.2. The Radius vendor component itself (`Studio Player Component` in `StudioPlayer2.6.2.sit.hqx`) sits in a StuffIt method-13 resource fork that the available tools could not unpack, so it was not examined.
- [ITU-T T.81](https://www.itu.int/rec/T-REC-T.81): existing in-tree JPEG tables, coefficient coding and DCT. No third-party code is imported.

## Packet

All header integers are big-endian. Version at byte 8 (16 bits); 0 has a 16-byte header with first entropy length at byte 0; versions 1 and 2 have a 32-byte header with first length at byte 20. The second entropy length is at byte 4 (zero for progressive). Byte 11 is the quantizer multiplier. Other fields are not interpreted; their vendor meanings remain unknown. Wiki's version-1 version word is internally contradictory; the decoder reference distinguishes 0/1/2 by the word at byte 8.

The first field starts immediately after the header. If present, the second starts at header length plus the first entropy length rounded up to 2048 bytes. The field lengths bound entropy reads, except that a stated length running past the packet end is cut to the packet (NihAV reads a progressive picture to the packet end): the public sample states more than the packet holds (airfone.mov frame 47: 4072 bytes after a 32-byte header in a 4096-byte packet). Reading to the packet end or to the cut length gives identical pictures for all 455 frames. Reject unsupported versions, zero first lengths, short headers, impossible lengths and truncated entropy. The reference expects packets of at least 2048 bytes; the writer pads to at least that size. The exact trailing padding convention is unverified.

Each field is independently coded, with raster-order 16x8 MCUs, four 8x8 blocks in order Y-left, Y-right, Cb, Cr. Edge blocks extend beyond the display rectangle and are cropped. Baseline JPEG Annex K Huffman tables and zigzag ordering apply; there is no byte stuffing or JPEG marker grammar. Quantization entries are the Annex K values in zigzag order scaled by (entry * multiplier + 25) / 50, clamped to 1..255. DC prediction starts at zero in centered coefficient space, with one predictor for luma and a second shared by both chroma components. AC syntax is baseline JPEG. First interlaced field goes to even rows, second to odd rows; odd interlaced heights are refused pending evidence. Output is 8-bit RGB from full-range YCbCr 4:2:2 using existing JPEG conversion. No inter-picture prediction is documented.

## Writer profile

Progressive version 0, fixed multiplier 10, opaque input converted through the shared RGB24 conversion (non-opaque input rejected), edge replication, standard luma/chroma tables, shared chroma DC predictor, unstuffed entropy. Every packet is a key frame. No claim of vendor interoperability until verified. No undocumented metadata or alternate FourCCs are synthesized.

## Observable behaviors

- Given a PGVV stream and a valid independently constructed neutral MCU, decoding yields neutral gray for all visible pixels, for each known header version.
- Given two separately coded fields, decoding weaves even and odd rows and resets the DC predictors per field.
- Given nonzero shared chroma deltas, the second chroma block inherits the first chroma predictor.
- Given malformed lengths, unknown versions or truncated entropy, decoding fails without reading outside a field.
- Given an RGB frame, encoding returns a PGVV key packet; the decoder recovers a constant neutral frame within quantization rounding. General color is lossy (4:2:2 and quantization).
- Given an unrelated FourCC, the decoder does not claim it.

- Given a PGVV packet muxed into AVI, QuickTime/MP4 or Matroska, demuxing preserves its FourCC and coded bytes.
- Given an opaque picture in another pixel layout, the writer converts it to RGB24; transparency is refused rather than silently discarded.

## Unverified

Vendor BGR24 frame comparisons, unknown flags/extradata, interlaced pictures from real files (none public), vendor acceptance of written packets, and Viewer integration require validation. Constructed tests are not evidence of interoperability.

Real sample, pixel check: each of the 455 version-1 pictures of airfone.mov was rewrapped as a baseline JPEG exactly the way the transcoder rewraps it (same coefficients, the table assignment above, per-component DC predictors, byte stuffing) and decoded by libjpeg-turbo 3.2.1 (`djpeg -dct int`). This decoder's RGB24 output matched all 455 pictures byte for byte; the SHA-256 of that output is pinned in the opt-in sample test. A constructed chroma-DC picture pins the chrominance table in the ordinary test run. The writer's packets for three 72x40 pictures went the same way (rewrapped, decoded by `djpeg`) and match this decoder byte for byte; that hash is pinned too.

Still unverified: output of the Radius vendor component itself, odd interlaced heights (the transcoder codes each field at half the height rounded down, which leaves the last line of an odd height uncoded, so they stay refused), unknown header flags, and vendor acceptance of written packets.

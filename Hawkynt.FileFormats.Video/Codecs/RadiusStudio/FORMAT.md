# Radius Studio Video (PGVV)

## Evidence and scope

- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Radius_Studio_Video): frame framing and shared chroma DC predictor.
- [Public corpus](https://samples.ffmpeg.org/V-codecs/PGVV-RadiusStudio/): airfone.mov and historical Radius components; the issue's original no-sample premise is obsolete.
- [NihAV](https://nihav.org/) (AGPL-3.0), [older PGVV decoder](https://github.com/Pheo/nihav/blob/main/nihav-misc/src/codecs/pgvv.rs), [refactored decoder](https://github.com/chiririll/nihav/blob/main/nihav-misc/src/codecs/pgvv.rs): behavioral references only (sourcing rung 2). The older implementation uses separate standard luma/chroma quantization tables; the refactored one appears to leave all selectors at zero. Prefer the earlier explicit selectors pending comparison to the vendor.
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

Vendor BGR24 frame comparisons, quantization-selector discrepancy, unknown flags/extradata, field order on actual interlaced samples, vendor acceptance of written packets, and Viewer integration require validation. Constructed tests are not evidence of interoperability.

Real sample: all 455 version-1 pictures of airfone.mov decode to coherent pictures with natural colour (visual inspection only; no independent decoder was run to compare pixels, so the chroma quantiser selection stays unconfirmed).

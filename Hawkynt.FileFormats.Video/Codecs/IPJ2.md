# ImagePower Motion JPEG 2000 (IPJ2)

## Supported packet profile

The AVI FourCC is IPJ2. FFmpeg maps it to JPEG 2000, and MPlayer routes it to its generic JPEG 2000 decoder. The supported subset is one complete T.800 Part 1 codestream (SOC through EOC), or a complete JP2 image, per packet. No proprietary prefix, field split, delta coding or orientation transform is inferred. The decoded raster is top-down Gray8 or RGB24, with dimensions from the image. An empty packet produces no new picture. Other FourCCs are not aliases.

The writer emits a complete lossless reversible J2K codestream per frame, eight-bit grayscale or RGB24, with no external codec dependency. It preserves timestamps and stream index; every packet is a keyframe. AVI and Matroska VfW carry the tag and BITMAPINFOHEADER through the existing generic container paths. MOV can preserve an existing sample entry; no vendor sample entry is synthesized. Gray8, RGB24, BGR24 and opaque packed RGBA/BGRA/ARGB are accepted. Non-opaque alpha and other input formats are refused rather than silently converted. The bounded read profile is one or three unsigned, full-resolution eight-bit components, zero image and tile origins, up to 16,777,216 pixels, at most 16,384 pixels per axis and 4,096 tiles. Other precisions, signed or subsampled components, alpha, non-zero origins and excessive geometry are refused. Boxed JP2 requires a single enumerated grayscale or sRGB colour specification agreeing with the component count; ICC profiles, palettes, component mappings and channel definitions are refused. Other JP2 metadata is not interpreted. Missing tile-parts, invalid tile-part lengths, missing SOD/EOC and concatenated codestreams are rejected before invoking the image reader. ROI, progression changes and packed packet headers remain subject to the image reader's existing refusals.

## Observable behaviour

- Given a complete independent JPEG 2000 packet tagged IPJ2, decoding yields the image raster; a second packet does not depend on the first.
- Given an empty packet, no new picture is returned.
- Given a non-JPEG 2000 or truncated packet, decoding rejects it.
- Given Gray8 or eight-bit packed RGB frames without transparency, encoding produces keyframes with the supplied timestamps; decoding reproduces the pixels exactly.
- Given inconsistent geometry or unsupported input format, encoding refuses it.
- Given an AVI carrying the encoded packets, demux preserves IPJ2 and FFmpeg can be asked to decode the raster independently.

## Evidence and limits

- https://www.ffmpeg.org/doxygen/trunk/riff_8c_source.html (LGPL-2.1-or-later, factual codec tag mapping)
- https://www.mplayerhq.hu/DOCS/codecs-status.html (MPlayer generic JPEG 2000 route)
- https://www.itu.int/rec/T-REC-T.800 (core JPEG 2000 specification)
- https://wiki.multimedia.cx/index.php/ImagePower_MJPEG2000 (tag only)
- https://www.mplayerhq.hu/DOCS/HTML/en/menc-feat-video-for-windows.html (vendor DLL jp2avi.dll, documented flip requirement)
- https://samples.ffmpeg.org/drivers32/newcodecpack/ (vendor DLL archive)

The proprietary DLL is a potential rung-2 oracle, not a source to copy. No vendor-produced packet or vendor-decoded output has been examined. The standard-packet subset is not a claim about all ImagePower variants, vendor private data, native orientation, or whether the vendor writer/reader accepts this profile. These need a real vendor corpus and oracle. No external implementation code is copied.

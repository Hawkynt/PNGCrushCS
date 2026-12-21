# Hasselblad / Imacon FFF raw (issue #599)

## Authority and scope

This document specifies the read-side behavior of Hasselblad/Imacon FFF in PNGCrushCS. Despite the issue title, its explicit **Scope** excludes a writer. An FFF writer and FFF export through Convert are not claimed. Existing MAGGI Hairstyles `.fff` read/write behavior must remain unchanged.

FFF is a TIFF-based container, not a byte-prefix signature unique to Hasselblad. Dispatch requires both valid TIFF structure and a Hasselblad or Imacon manufacturer identifier, without accidentally claiming arbitrary TIFF, DNG, JPEG, PNG, BMP, or MAGGI FFF. Files with an FFF extension but no such identity are refused as Hasselblad FFF.

## Observable behaviors (Given / When / Then)

1. **Identity** — Given a valid little- or big-endian TIFF containing a Hasselblad/Imacon Make, when detecting the format, then FFF sensor handling is selected; given a MAGGI FFF, then its pre-existing handler remains selected.
2. **CFA** — Given TIFF IFD chains with the image in a SubIFD, when decoding, then the full-resolution raw strip is selected instead of the smaller RGB preview, and its original unscaled samples are exposed through `CameraRawSensor`.
3. **Uncompressed** — Given a valid 16-bit, single-channel CFA strip (Compression 1), when decoding, then each sensor word is interpreted with the file's byte order and returned unchanged.
4. **Hasselblad LJPEG** — Given Compression 7 with lossless JPEG SOI/SOF3, when decoding, then Hasselblad's pixel-pair predictor/Huffman layout is used, not the generic ITU T.81 single-pixel decoder; decoded raw samples must match LibRaw's `unprocessed_raw -T`.
5. **Multiple captures** — Given 4- or 16-shot material with individually addressable full-resolution exposures, when reading, then the reader exposes the actual count and each exposure by index, rejecting inconsistent or truncated frames.
6. **Imacon** — Given a supported Ixpress FFF or multishot RGB sensor layout, when decoding, then its samples and channel layout are preserved without silently treating RGB as a Bayer mosaic.
7. **Header-only information** — Given valid headers, when reading image information, then geometry, bit depth, compression and frame count reflect the sensor data, without reading/decompressing the sensor strip.
8. **Malformed input** — Given invalid dimensions, strip ranges, IFD cycles, truncated entropy streams or unsupported variants, when reading, then a descriptive exception is raised; no preview is presented as successful sensor decoding.
9. **Compatibility** — Given existing TIFF-based camera RAW files and MAGGI `.fff`, when reading or detecting, then existing behavior remains unchanged.

## Evidence and implementation constraints

- Source ladder: compatible LGPL-2.1-or-later [rawspeed HasselbladLJpegDecoder](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decompressors/HasselbladLJpegDecoder.cpp) and [LibRaw load_mfbacks](https://github.com/LibRaw/LibRaw/blob/master/src/decoders/load_mfbacks.cpp). Attribution is required for any translated implementation.
- TIFF/EXIF structures: TIFF 6.0 and manufacturer tags, independently checked against real FFF files. A typical CFV-50 uses an 8-bit RGB preview at IFD0 and a 16-bit CFA in SubIFD0; Compression 7 begins `FF D8 FF C3`.
- Oracle: LibRaw `unprocessed_raw -T` (or `simple_dcraw -D -4 -T`), not `dcraw_emu -D`.
- Reference corpus: raw.pixls.us CFV-50, H-series, X-series, H6D multishot and Imacon Ixpress.
- Preserve sensor values exactly; the renderer applies presentation-only demosaicing, black/white levels and white balance.
- Limit dimensions, total samples and every TIFF offset/length before allocating. Treat unsupported compression/layout combinations explicitly.
- Writer, lossless sensor re-encoding, and raw metadata preservation on output are excluded by the issue's own **Writing: Writer out of scope** sentence.

## Acceptance and evidence

Tests must cover constructed uncompressed files (including endian variants, SubIFD and odd geometry), invalid signature and strip ranges, MAGGI refusal audit, independent compressed examples, LibRaw exact-CFA comparison, multi-shot samples, and viewer load/convert-to-other-formats. Record any cases which cannot be exercised by CI or the available corpus without claiming they passed.

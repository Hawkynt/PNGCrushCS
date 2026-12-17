# Hasselblad / Imacon Flexible File Format (FFF)

Issue #599 — read-only. FFF is a classic TIFF container, not the unrelated MAGGI Hairstyles record. The original issue explicitly excludes a writer; a developed RGB picture is not a camera capture.

## Evidence and scope

No published vendor bitstream specification was located. Sourcing rung 1: the LGPL-2.1-or-later RawSpeed [ThreefrDecoder](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decoders/ThreefrDecoder.cpp), [HasselbladLJpegDecoder](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decompressors/HasselbladLJpegDecoder.cpp) and [HasselbladDecompressor](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decompressors/HasselbladDecompressor.cpp); LibRaw [load_mfbacks.cpp](https://github.com/LibRaw/LibRaw/blob/master/src/decoders/load_mfbacks.cpp), [tiff.cpp](https://github.com/LibRaw/LibRaw/blob/master/src/metadata/tiff.cpp), and [identify.cpp](https://github.com/LibRaw/LibRaw/blob/master/src/metadata/identify.cpp) (LGPL-2.1 option). TIFF directory mechanics follow TIFF 6.0.

* Identification: classic II/MM TIFF, Make Hasselblad or Imacon, with raw directory indicators, or Imacon private raw-data tag 46275. Exclude DNGVersion and ordinary TIFFs without raw indicators. Prioritise this before generic TIFF; MAGGI retains its own signature.
* Follow next-IFD and SubIFD offsets, reject cycles and unreasonable counts; select raw CFA directories (photometric 32803, CFA pattern tags), not 8-bit RGB previews. A 2x2 RGGB default follows RawSpeed where no CFA tags are supplied. Read declared black/white levels and as-shot neutral/matrix where present.
* Compression 1: 16-bit samples in TIFF byte order; strips must cover the exact raster. Preserve all sensor samples before development.
* Compression 7: SOI, SOF3, DC Huffman tables and SOS use JPEG marker syntax; the entropy data is not ordinary lossless JPEG. It consists of little-endian 32-bit words consumed most-significant bit first. For each adjacent photosite pair, read both Huffman categories before either signed difference. A category of 16 consumes 16 bits; the value 65535 means -32768. Reset the two predictors at each row to the initial precision midpoint; store modulo 65536. For predictor 11 LibRaw additionally uses the difference of the corresponding half-valued predictors two rows above. Multi-sample streams encode pairs per shot before applying the differences in the sample order identified by LibRaw; for more than one sample shift the stored value right one before the 16-bit cast. Expose the individually encoded shots instead of inventing a fused high-resolution picture. Restart intervals and nonzero point transforms are not supported by the references.
* Ixpress: tags 46274/46279 contain sensor dimensions, crops and white balance; tag 46275 is the raw payload. The geometry block begins 40 bytes after 46274 (78 after 46279); six LONG values are raw width/height and left/right/top/bottom borders (low three bits). The three FLOAT multipliers start 76 bytes after that geometry. Orientation is stored 114 bytes after the multipliers. LibRaw also documents the 7262-wide special case. A payload exactly six bytes per active pixel is linear RGB16; otherwise CFA is unpacked. Preserve the crop for display.
* Expose every independently described raw IFD as a page as well as individually encoded shots, with header-only info matching the RGB24 developed picture, and expose exact 16-bit samples via the sensor API. Avoid retaining all developed pages in memory.
* Refuse unknown compression, malformed dimensions, invalid strip lengths, invalid Huffman codes and truncated payloads; do not silently substitute previews. Undocumented proprietary maker-note processing, model-specific colour calibration and reconstructing a high-resolution 4/16-shot composite from physical captures are outside the established decoding contract. Some 16-shot files store only a composite, not original captures; do not fabricate sixteen pages.
* No output FFF writer and no writer-oracle claim.

## Observable behaviour

Given a TIFF FFF with an RGB preview and a CFA SubIFD, when detected and decoded, then the sensor dimensions and exact samples come from the CFA and the registered format is HasselbladFff.
Given equivalent MAGGI, PNG, BMP, JPEG or ordinary TIFF data, when passed to the FFF reader, then it refuses it and MAGGI retains its own registry identity.
Given known packed Huffman categories and positive/negative differences, when decoded, then the exact sensor values match the reference pair order, predictor reset and word ordering.
Given several CFA IFDs or an interleaved multi-shot scan, when a page is selected, then that page's own sensor samples are returned and the info reports the page count.
Given an Ixpress private raw payload and geometry, when decoded, then CFA or linear RGB samples and active crop match that geometry.
Given corrupted directory, geometry, strip or entropy data, when read, then the reader throws a descriptive exception, not a cropped or zero-padded plausible image.

Real file interoperability must be checked with LibRaw `unprocessed_raw -T` (not dcraw_emu -D) against raw.pixls.us FFF samples and Ixpress files. Constructed tests prove the layout and the arithmetic but do not certify every camera model. 

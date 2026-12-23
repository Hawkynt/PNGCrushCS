# Pentax PEF sensor compression (TIFF 65535)

Scope: issue #601. This is a reader for Pentax/Ricoh PEF (and the historical
PTX extension alias), not a new TIFF container or a camera-authentic writer.
Pentax DNG using compression 7 remains the responsibility of the DNG reader.
The existing generic CameraRaw RGB TIFF writer is unchanged; it does not
write compressed sensor data.

## Layout

* Classic TIFF (II or MM), Pentax or Ricoh Make, raw IFD compression 65535,
  one sample per pixel, 12 or 14 bits. Follow the IFD chain and SubIFDs, not
  JPEG thumbnail dimensions. Each compressed image uses one strip whose
  offset and byte count bound the entropy stream.
* EXIF IFD tag 0x8769 leads to MakerNote 0x927c. AOC NUL notes have an
  independent II/MM mark at byte 4, IFD at byte 6 and file-relative
  offsets; PENTAX notes have II/MM at byte 8, IFD at byte 10 and
  note-relative offsets. Huffman table tag 0x0220 (UNDEFINED) uses the
  note's byte order. Absence of the tag selects the legacy code table.
* The table begins with a 16-bit value plus 12 giving the number of symbols
  (12–15), followed by 12 reserved bytes, then that many 16-bit prefixes
  left-aligned to a 12-bit word and the same number of byte code lengths
  (1–12). The symbol is the zero-based category index. No overlapping
  prefixes are allowed. Legacy table uses canonical codes with counts
  0,2,3,1,1,1,1,1,1,2,0,0,0,0,0,0 and categories
  3,4,2,5,1,6,0,7,8,9,10,11,12 in that order.
* Entropy is MSB first, with no JPEG markers or byte stuffing. Decode a
  category, then that many magnitude bits; zero category is zero delta.
  A nonzero magnitude below 2^(category-1) means magnitude minus
  (2^category-1). Predict from two columns left, or for the first two
  columns from the same column two rows above (zero in the first two
  rows). Add the signed delta and retain the original unsigned sample.
* Bayer metadata from TIFF when present; default RGGB per RawSpeed.
  Monochrome photometric interpretation has no colour filter.
  Pentax MakerNote 0x0200 contains four black levels, 0x0201 contains
  four white-balance coefficients (red, green, green, blue).
* Pixel shift: four equal-size single-channel sensor IFDs, in directory
  order, exposed as separate images rather than silently discarding
  exposures or inventing a motion-correction algorithm. A file explicitly
  marked as pixel shift (Quality 7) must have four such frames.

## Observable requirements

* Given a valid PEF with a default or explicit Huffman table, when
  ReadSensor decodes it, then every 12/14-bit sample equals the encoded CFA,
  including negative deltas, alternating horizontal predictors and vertical
  predictors after row two.
* Given four matching sensor IFDs, when opening or inspecting the file,
  then the frame count is four and each frame is independently accessible.
* Given TIFF with another maker or a JPEG/PNG/BMP renamed PEF/PTX, when
  checking the signature, then it is not claimed as Pentax sensor data.
* Given a bad table, impossible geometry, out-of-range reconstructed sample,
  invalid strip or truncated entropy, when reading, then the reader refuses
  it with InvalidDataException rather than returning a preview as a valid
  decoded sensor.

## Provenance and validation

Rung 1: the LGPL-2-or-later RawSpeed PentaxDecompressor.cpp and PefDecoder.cpp
supply legacy constants, modern table structure and the predictor; TiffIFD.cpp
supplies MakerNote offset conventions. LibRaw decoders_dcraw.cpp independently
describes explicit prefix expansion and predictive differences; its
decoders_libraw.cpp describes the four equal-size IFDs. ExifTool Pentax tags
documents the metadata. No public normative Pentax bitstream specification
was located. Use the existing LibRaw oracle helper with unprocessed_raw
-T for actual PEF corpus samples; synthetic fixtures hold known CFA values.
RawSpeed refuses multiple strips, dimensions beyond 8384 x 6208 and odd
widths; the predictor itself supports odd widths, which can be tested
synthetically. Real-camera crop, colour calibration and PTX alias are
subject to sample verification.

References:
* https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decompressors/PentaxDecompressor.cpp
* https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decoders/PefDecoder.cpp
* https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/tiff/TiffIFD.cpp
* https://github.com/LibRaw/LibRaw/blob/master/src/decoders/decoders_dcraw.cpp
* https://github.com/LibRaw/LibRaw/blob/master/src/decoders/decoders_libraw.cpp
* https://exiftool.org/TagNames/Pentax.html
* https://raw.pixls.us/

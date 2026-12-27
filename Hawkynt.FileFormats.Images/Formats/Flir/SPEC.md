# FLIR radiometric thermal images

Issue #609 explicitly specifies read-only support. A writer must not invent sensor counts,
camera calibration, or identities. There is no registry write operation for this family.

Registered as two formats: `Flir` (FFF frames from `.fff`, `.seq`, `.csq` and radiometric
JPEGs) and `FlirFpf` (`.fpf`).

## Decisions settled by the samples

- Every RawData and CameraInfo record seen carries its own byte order mark (word 0 = 2),
  little-endian even inside big-endian directories; the record's mark, not the directory,
  decides how its fields and uncompressed samples are read. RawData subtypes seen: 2 raw,
  3 PNG, 4 JPEG-LS (CSQ); EmbeddedImage subtype 5 JPEG with mark 3.
- PNG-stored counts are byte-swapped in all three PNG samples (AX8, i7-class, unnamed):
  each PNG sixteen-bit sample holds a little-endian count. The reader always swaps; no
  sample contradicts it.
- A frame ends at the furthest of its directory's end and its records' ends; the next FFF
  header must follow immediately. The last CSQ frame of Thermimage's sample declares four
  bytes more than the file holds, its JPEG-LS stream ending in its own end marker: a record
  may overrun the data by at most 16 bytes, is cut to what is there, and its codec decides
  whether that is whole (hypothesis from one sample).
- Radiometric JPEG images, in order: the thermal counts, the JPEG photo itself, then any JPEG
  or PNG pictures embedded in the frame. Sequences: each frame's counts, then its embedded
  pictures. Counts are Gray16 (big-endian), unscaled.
- Detection: `FFF\0` with a version 100–199 in either byte order. MAGGI `.fff` (signature at
  0x1C4) and Hasselblad `.fff` (TIFF) are unaffected. A radiometric JPEG stays a JPEG for the
  registry, so the optimizer and the viewer keep treating it as the photo it is;
  `FlirReader.IsRadiometricJpeg` (APP1 `FLIR\0` among the marker segments before the scan,
  eight bytes of it suffice) tells it apart, and `FlirReader` reads its thermal frame.
- Temperatures: `ToKelvin` is the direct inversion B / ln(R1 / (R2 (S + O)) + F);
  `ToKelvinCompensated` follows flirpy's raw2temp (reflected, two-pass atmosphere, window).
  Either is null without usable calibration (R1, R2, B zero or not finite; emissivity or
  window transmission outside (0, 1]).
- FPF: little-endian unless the version's low word is 0; header length is the image data
  offset. UInt16 data projects to Gray16, the other pixel formats to GrayF32; `Values`
  keeps every stored value at double precision.

## Binary layout and observable behavior

- FFF begins with `FFF\0`. The 64-byte file header contains the uint32 version (100–199) at
  20, directory offset at 24, and entry count at 28; the version discriminates directory
  endianness. Each 32-byte directory entry contains uint16 type/subtype at 0/2, uint32
  version/index at 4/8, payload offset/length at 12/16, parent/object/checksum at 20/24/28.
  Offsets are relative to the frame. Empty entries are skipped; non-empty records, including
  unknown records, are retained verbatim. Check all extents before slicing.
- RawData (type 1) has a 32-byte image header; the uint16 value 2 at offset 0 identifies
  its independent byte order, width/height at 2/4. The following bytes are tightly packed
  unsigned 16-bit samples (subtypes 1/2), PNG (3), or JPEG-LS (CSQ). Decode to Gray16 in
  the core's big-endian layout, with exact count values, never a colorized preview.
  PNG-stored counts often have reversed byte order: expose explicit byte-order selection,
  default to the commonly observed swapped samples. Retain the encoded record.
- EmbeddedImage (0x0e) contains its own 32-byte header (byte-order discriminator 3),
  followed by JPEG; expose as an additional image. Undocumented DAT and YCbCr PNG
  embedded previews are retained but are not rendered as RGB.
- CameraInfo (0x20), independently ordered (discriminator 2), contains floats for
  emissivity, distance, reflected/atmospheric/window temperatures in K, transmission
  at 32..52, humidity at 60, Planck R1/B/F at 88/92/96, atmospheric coefficients
  at 112..128, signed Planck O at 776 and R2 at 780. Keep optional raw range and
  all other fields in the record bytes. Provide direct Planck inversion in kelvin,
  plus compensated inversion using the published atmospheric/window equations.
  Missing or invalid calibration must not silently manufacture temperatures.
- PaletteInfo (0x22), measurement, GPS, text, gain/dead maps and other metadata
  records remain individually inspectable as original bytes; palette does not
  transform the raw counts.
- Radiometric JPEG has APP1 segments starting `FLIR\0`; at +6 is zero-based
  part number and +7 is last part number. Concatenate payloads after +8 by part
  number. Reject inconsistent counts, duplicate/missing parts and overrun.
  Detection must inspect JPEG marker segments, not search compressed pixel data
  for arbitrary magic. The ordinary JPEG and MAGGI/Imacon FFF signatures must
  remain independent.
- SEQ/CSQ are concatenations of FFF frames. Frame extent is the maximum of
  directory end and every nonempty record end. Do not locate frames by searching
  inside raw pixels. Expose all thermal frames, with JPEG previews immediately
  after their associated thermal image. Refuse AFF-based legacy sequences.
- FPF begins `FPF Public Image Format\0`; version at 32 (1/2), image offset at 36,
  image type at 40, pixel format at 42, width/height at 44/46. Formats 0/1 use
  unsigned 16/32-bit values (tkimg interpretation), 2/3 are IEEE float/double.
  The original values and header must remain accessible; Gray16/GrayF32 are
  display/conversion projections (32-bit integers/doubles may narrow when
  projected). No calibration is applied to already converted FPF samples.
  Object parameters at 480–516; image types have conflicting names in the
  vendor v1 header and ExifTool's observed v2 mapping, so preserve the numeric
  code rather than assume a unit or convert it. Header length comes from
  image data offset, not a fixed sizeof structure.
- Limit decoded geometry to 64 Mi pixels per image, and check payload size,
  geometry and codec headers before allocating; malformed data fails rather
  than returning a partial plausible thermal frame.

## BDD acceptance

Given independently constructed BE/LE FFF directories and RawData, when opened,
then every sample and unknown record is preserved. Given multiple FFF frames or
out-of-order JPEG APP1 fragments, then every frame, in order, is available.
Given FPF formats, then the native stored values remain available and projected
images have the correct dimensions. Given invalid offsets, dimensions, missing
parts, or an ordinary JPEG/PNG/BMP, then the FLIR reader refuses the input.
Given calibration, the direct Planck equation and compensation can be evaluated
without display mapping. Given no calibration, no temperature is inferred.
Header inspection reports the same primary dimensions and frame count as decoding.

## Verification

Against ExifTool 13.70's RawThermalImage per frame, decoded by imagecodecs (PNG, CharLS
JPEG-LS): all frames of AX8, flir_example, zenmuse_xtr, IR_2412 (JPEG), Duo Pro R BE and
T420 LE FFF, SampleSEQ (2 frames), test.seq (7) and SampleCSQ (8; frames 1–7 decoded by
CharLS from the streams the directories locate, because ExifTool reads only the first).
Centre-pixel temperatures agree with flirpy's equations fed ExifTool's calibration within
0.01 K for eight samples. ExifTool's own stripped `t/images/FLIR.jpg` (120×120 record, 8×8
placeholder PNG) is refused. No FPF sample was available: FPF rests on the header tables
and synthetic files.

## Sources and scope

Rung 1, for the temperature compensation only: flirpy's
[`raw2temp`](https://github.com/LJMUAstroecology/flirpy/blob/main/src/flirpy/util/raw.py) (MIT), converted.
flirpy describes it as roughly ported from Thermimage's `raw2temp.R` (GPL-3); what it carries is the published
Minkina and Dudzik model and its constants, recorded in THIRD_PARTY_NOTICES for the owner's judgement.
Layout references, no code taken: [flirpy FFF and SEQ](https://github.com/LJMUAstroecology/flirpy/tree/main/src/flirpy/io)
(MIT) and the [tkimg FPF reader](https://github.com/Starlink/tkimg/blob/master/flir/flir.c)
(Tcl/Tk licence). Rung 2: [ExifTool FLIR record definitions](https://github.com/exiftool/exiftool/blob/master/lib/Image/ExifTool/FLIR.pm)
(Perl Artistic/GPL) and [JPEG fragment layout](https://github.com/exiftool/exiftool/blob/master/lib/Image/ExifTool.pm):
facts only, not implementation code. Atmospheric coefficients/formulas are
published in Minkina and Dudzik, *Infrared Thermography: Errors and Uncertainties*,
and documented by [flirpy](https://github.com/LJMUAstroecology/flirpy/blob/main/src/flirpy/util/raw.py).
The public flirpy BE/LE sample headers and ExifTool text dump corroborate the
directory layout and raw 16-bit samples; other public samples are linked in issue #609.
No external writer oracle is claimed. Unknown proprietary record semantics, AFF,
and undocumented preview layouts are explicitly outside the pixel-decoding scope.

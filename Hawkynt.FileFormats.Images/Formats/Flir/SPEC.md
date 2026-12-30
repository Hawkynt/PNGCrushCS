# FLIR radiometric thermal images

The implementation from issue #609 is read-only. The authoring profiles below take
sensor counts, camera calibration and identities from caller data or an original file.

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
placeholder PNG) is refused. Native FPF and independently authored files are covered below.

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
Native FLIR application acceptance, AFF and undocumented preview writers remain open.


## FPF authoring profile

The checked native profile is version 2, little-endian, with 892 bytes before
the raster. For new interoperable files use this profile, with positive
16-bit dimensions and exactly width × height samples in top-down, tightly
packed raster order. All numeric fields and pixels share the file's byte
order. Use the complete 32-bit version word to choose endianness and accept
versions 1 and 2 as distinct profiles. ExifTool recognizes version 2 with
either byte order, including a declared 1024-byte pixel offset. Native
producer evidence is available for little-endian version 2.

The following table defines the version 2 header. Offsets are hexadecimal
and relative to the file. String fields occupy 32 bytes including any
terminator and padding. Preserve complete original fields on rewrite. For
new text, write zero-terminated ASCII within the field width and zero-fill
the rest. Preserve the bytes of any extension between 0x37c and the declared
pixel offset.

| Offset | Encoding | Meaning |
| --- | --- | --- |
| 000 | 32 bytes | ASCII `FPF Public Image Format`, then NUL and padding |
| 020, 024 | u32 each | Version 2, byte offset of first sample |
| 028, 02a | u16 each | Image type and sample type |
| 02c, 02e | u16 each | Width and height |
| 030, 034 | u32 each | External trigger count and sequence frame number |
| 038–077 | 64 bytes | Reserved |
| 078, 098, 0b8 | 32 bytes each | Camera model, part number and serial |
| 0d8, 0dc | f32 each | Camera range minimum and maximum in kelvin |
| 0e0, 100, 120 | 32 bytes each | Lens name, part number and serial |
| 140, 160, 180 | 32 bytes each | Filter name, part number and serial |
| 1a0–1df | 64 bytes | Reserved |
| 1e0, 1e4 | f32 each | Emissivity fraction, object distance in metres |
| 1e8, 1ec, 1f0 | f32 each | Reflected and atmospheric temperatures in kelvin, humidity fraction |
| 1f4, 1f8 | f32 each | Computed and estimated atmospheric transmission fractions |
| 1fc, 200, 204 | f32 each | Reference and external optics temperatures in kelvin, external optics transmission fraction |
| 208–247 | 64 bytes | Reserved |
| 248–263 | 7 × i32 | Year, month, day, hour, minute, second, millisecond. No time zone field |
| 264–2a3 | 64 bytes | Reserved |
| 2a4–2bb | 6 × f32 | Camera, calculated and actual scale pairs, minimum then maximum within each pair |
| 2bc–37b | 192 bytes | Reserved |

The tkimg and original sample's IDL definitions agree on the nonoverlapping
filter field offsets. ExifTool 13.70 reads FilterPartNumber at 0x150, inside
the preceding slot. A fixture with distinct strings at 0x140, 0x160 and 0x180
returns an empty part number from that ExifTool version. Use 0x160 when
writing the layout above.

Pixel types 0 through 3 are u16, u32, IEEE binary32 and IEEE binary64.
Serialize the selected type directly. Keep all bits of unchanged samples on
rewrite, including exceptional float values and the sign of zero. Do not
route typed values through the GrayF32 projection. Keep the numeric image
type independently of pixel type. Version 1's producer documentation names
type 0 temperature, 2 differential temperature, 4 object signal and 5
differential object signal. ExifTool's interpretation of the version 2
family labels numeric values 0–3 as temperature, differential temperature,
object signal and differential object signal. Native evidence here settles
only version 2 type 0 (temperature in kelvin). Require the caller to choose
the other numeric values and their meaning explicitly. The documented
version 1 date/time layout is four bytes longer than version 2. Version 1
scale locations, native exports and the big-endian producer dialect still
need original examples before offering them as named export profiles.

### FPF acceptance data

The original [FLIR A320 Researcher export](https://github.com/achristen/Flir-Public-Format/blob/master/example1.fpf)
is 308,092 bytes, with SHA-256
`5bcd2e319d5277a5793a39cb7e0e9ad0733f8b25c91cf8711f9eee2cc47f43e0`.
It is version 2, image type 0, pixel type 2, 320 × 240, sequence frame 1.
The timestamp fields decode to 2012-12-07 16:09:24.232. Its 76,800
little-endian float words have SHA-256
`608e5445ee23888d01e8a916e1431dfab2bbad2b7140e75dabe1b3de75b5d839`.
TkImg's typed row readers return that raster exactly.

Eight additional fixtures use dimensions 3 × 2, type codes 0 through 3,
and both byte orders. Their typed payloads are as follows.

| Pixel type | Samples in raster order |
| --- | --- |
| 0 | 0, 1, 32767, 32768, 65534, 65535 |
| 1 | 0, 1, 2147483647, 2147483648, 4294967294, 4294967295 |
| 2 | -20.125, -0.0, +0.0, 273.125, 308.75, 65535.25 |
| 3 | -20.125, -0.0, +0.0, 273.125, 308.75, 1.0000000000000002 |

For each fixture ExifTool 13.70 independently recognized geometry, type,
byte order, 892- or 1024-byte offset, trigger/frame 7/23, camera model,
emissivity, distance, humidity, timestamp with milliseconds, and the last
scale field. The pinned [tkimg row readers](https://github.com/Starlink/tkimg/blob/8962052e0550882122eddd6c4a51534d279eb28a/base/tkimgMap.c)
were exercised with that payload offset, byte order and type, and returned
all six typed samples bit-for-bit. This was a headless row-level check.
TkImg's full FPF plugin reads the fixed 892-byte little-endian header.

## FFF and radiometric JPEG authoring

Use a frame-relative directory and preserve each record's own byte
order. A passthrough writer can keep the original file header, directory
slots, alignment/gap bytes, each full record and any bytes beyond the last
record. Given a replacement record, update its length and any offsets that
move. Parent and object fields retain their original values. Preserve
checksum fields in a byte-identical copy. The native samples below use zero
record checksums, so zero is the verified profile for newly constructed
records. A nonzero checksum's algorithm requires a separate oracle before
rewriting a covered record. Keep the complete CameraInfo, palette,
measurement and calibration records supplied with a matching sensor raster.
Editing named calibration fields and preserving opaque records are separate
choices available to the caller.

For newly constructed 16-bit rasters, use a 32-byte RawData header with
the word 2, width and height in the record byte order. Copy the remaining
26 bytes from a matching source header when available. With subtype 2
append the counts directly in that order. With subtype 3 and the observed
little-endian RawData profile, encode a Gray16 PNG whose numeric samples
are byte-reversed counts. PNG stores its own samples in network order.
These two operations are both necessary for the independent reader to
recover the caller's counts. Exact PNG chunk choices and compression level
may vary. Subtype 4 JPEG-LS has read-side evidence from the original CSQ
samples listed above. External authoring checks for subtype 4, every
sequence producer dialect, and edited proprietary metadata remain open.

To attach a complete FFF frame to a JPEG, choose fragments up to 65,525
bytes each, at most 256 fragments. Prepend the six bytes
`46 4c 49 52 00 00`, the fragment index, and the final index. Emit each
as APP1 with a big-endian segment length of fragment length plus 10.
Place the segments before the first scan, retaining unrelated JPEG
segments and scan bytes when modifying an existing photo. To replace a
thermal attachment, replace the original FLIR fragment set as a unit.
The independent checks below used 24,000-byte fragments.

### FFF and JPEG acceptance data

The [Duo Pro R and T420 reference frames](https://github.com/LJMUAstroecology/flirpy/tree/main/test/test_data)
provide big- and little-endian directories, respectively, and little-endian
RawData and CameraInfo in both cases. Their directory offsets are both 64.
The Duo Pro R directory has 14 slots, including 11 empty slots, with RawData,
CameraInfo and a type 43 record. The T420 directory has two slots, CameraInfo
then RawData. Byte-preserving assembly reproduced both original files.
The original file SHA-256 values are
`31d7c41c0c3a9fb56e82ae14dac35a0ad099fa001fb324417468433dbef32722`
and `cef187364772bd7bb0a563505b44fc99dba791dfcc9971a370813497d0b88306`.

Starting from the 64-byte T420 file header and CameraInfo record, two fresh
directory slots at offset 64 describe CameraInfo (type 32, subtype 0,
version 105, index 1) and RawData (type 1, version 100, index 2).
CameraInfo starts at 128 and RawData immediately follows its 2,428 bytes.
The RawData prefix comes from the original T420. Its 320 × 240 samples are
`(1000 + 31*x + 79*y + 3*x*y) mod 60000`, with zero-based coordinates.
Directory versions remain 100. Parent, object and checksum fields are zero.
For both directory byte orders, ExifTool 13.70 extracted every count from
both subtype 2 and subtype 3 as standalone FFF and again from multipart JPEG.
Camera model metadata survived all eight cases. The JPEGs used seven APP1
segments for subtype 2, and three for subtype 3.

# Hasselblad / Imacon Flexible File Format (FFF)

Issue #599. Hasselblad FFF and 3FR use classic TIFF containers. The managed registration reads captures. Authoring takes the original CFA planes or the explicitly selected Ixpress RGB16 plane, together with the capture metadata.

## Evidence and scope

No published vendor bitstream specification was located. Sourcing rung 1: the LGPL-2.1-or-later RawSpeed [ThreefrDecoder](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decoders/ThreefrDecoder.cpp), [HasselbladLJpegDecoder](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decompressors/HasselbladLJpegDecoder.cpp) and [HasselbladDecompressor](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decompressors/HasselbladDecompressor.cpp); LibRaw [load_mfbacks.cpp](https://github.com/LibRaw/LibRaw/blob/master/src/decoders/load_mfbacks.cpp), [tiff.cpp](https://github.com/LibRaw/LibRaw/blob/master/src/metadata/tiff.cpp), and [identify.cpp](https://github.com/LibRaw/LibRaw/blob/master/src/metadata/identify.cpp) (LGPL-2.1 option). TIFF directory mechanics follow TIFF 6.0.

* Identification: classic II/MM TIFF, Make Hasselblad or Imacon, with raw directory indicators, or Imacon private raw-data tag 46275. Exclude DNGVersion and ordinary TIFFs without raw indicators. Prioritise this before generic TIFF; MAGGI retains its own signature.
* Follow next-IFD and SubIFD offsets, reject cycles and unreasonable counts; select raw CFA directories (photometric 32803, CFA pattern tags), not 8-bit RGB previews. A 2x2 RGGB default follows RawSpeed where no CFA tags are supplied. Read declared black/white levels and as-shot neutral/matrix where present.
* Compression 1: 16-bit samples in TIFF byte order; strips must cover the exact raster. Preserve all sensor samples before development.
* Compression 7: SOI, SOF3, DC Huffman tables and SOS use JPEG marker syntax; the entropy data is not ordinary lossless JPEG. It consists of little-endian 32-bit words consumed most-significant bit first. For each adjacent photosite pair, read both Huffman categories before either signed difference. A category of 16 consumes 16 bits; the value 65535 means -32768. Reset the two predictors at each row to the initial precision midpoint; store modulo 65536. For predictor 11 LibRaw additionally uses the difference of the corresponding half-valued predictors two rows above. Multi-sample streams encode pairs per shot before applying the differences in the sample order identified by LibRaw; for more than one sample shift the stored value right one before the 16-bit cast. Expose the individually encoded shots instead of inventing a fused high-resolution picture. Restart intervals and nonzero point transforms are not supported by the references.
* Ixpress: tags 46274/46279 contain sensor dimensions, crops and white balance; tag 46275 is the raw payload. The geometry block begins 40 bytes after 46274 (78 after 46279); six LONG values are raw width/height and left/right/top/bottom borders (low three bits). The three FLOAT multipliers start 76 bytes after that geometry. Orientation is stored 114 bytes after the multipliers. LibRaw also documents the 7262-wide special case. A payload exactly six bytes per active pixel is linear RGB16; otherwise CFA is unpacked. Preserve the crop for display.
* Expose every independently described raw IFD as a page as well as individually encoded shots, with header-only info matching the RGB24 developed picture, and expose exact 16-bit samples via the sensor API. Avoid retaining all developed pages in memory.
* Refuse unknown compression, malformed dimensions, invalid strip lengths, invalid Huffman codes and truncated payloads; do not silently substitute previews. Undocumented proprietary maker-note processing, model-specific colour calibration, Hasselblad multi-shot full-RGB composite layout and reconstructing high-resolution 4/16-shot composites from physical captures are outside the established decoding contract. The reader limits each capture to 120 million stored samples to bound allocations. Some 16-shot files store only a composite, not original captures; do not fabricate sixteen pages.

## Observable behaviour

Given a TIFF FFF with an RGB preview and a CFA SubIFD, when detected and decoded, then the sensor dimensions and exact samples come from the CFA and the registered format is HasselbladFff.
Given equivalent MAGGI, PNG, BMP, JPEG or ordinary TIFF data, when passed to the FFF reader, then it refuses it and MAGGI retains its own registry identity.
Given known packed Huffman categories and positive/negative differences, when decoded, then the exact sensor values match the reference pair order, predictor reset and word ordering.
Given several CFA IFDs or an interleaved multi-shot scan, when a page is selected, then that page's own sensor samples are returned and the info reports the page count.
Given an Ixpress private raw payload and geometry, when decoded, then CFA or linear RGB samples and active crop match that geometry.
Given corrupted directory, geometry, strip or entropy data, when read, then the reader throws a descriptive exception, not a cropped or zero-padded plausible image.

## Real files

Two quirks of real files, both matching LibRaw and RawSpeed: the H4D-40 and H6D-100c multi-shot bodies end the lossless scan without an EOI marker (decoding stops once every sample is read; a scan that runs out of bits is still refused), and the Ixpress CF132/CF-22, CFV-16, H3D-39 and H4D-60 3FR files state the uncompressed size as the byte count of their compressed strip, which then runs past the end of the file (the strip is read up to the end of the file).

Verified with `HasselbladFffTests.RealFffCfaCorpus_MatchesLibRaw` (`CAMERA_RAW_CORPUS`) against all 22 FFF and 3FR files on raw.pixls.us: CFV-50, CFV-50c, H4D-40, H4D-50, H5D-40, H5D-50c, H6D-100cMS (one shot), X1D, X1D II, X2D 100C, CFV 100C, CFV II 50C, CF132 (Ixpress), CFV, H3D-39 and H4D-60. Twenty-one match LibRaw `unprocessed_raw -T` sample for sample. The H4D-60 3FR differs from LibRaw by 256 in every sample because LibRaw starts the predictors at 0x8000 plus a Leaf `Rows_data` value from the file's PKTS block; it matches RawSpeed (`rstest -d`), which starts at 0x8000 like this reader. Still unchecked: physical 4- and 16-shot multi-shot captures and Ixpress files with the private 46275 payload (no samples found). 


## TIFF authoring profiles

Use the TIFF file byte order for directories, tag values, rational
metadata and uncompressed 16-bit words. Write IFD0 as an RGB preview,
with its own geometry and strip parameters, and link a CFA SubIFD using
330. The CFA directory carries the unrotated sensor width and height,
the appropriate `SamplesPerPixel`, 16-bit samples, CFA photometric
interpretation 32803, and the 2 × 2 dimensions and phase in 33421/33422.
An ordinary single-strip capture uses 273 for the full sensor strip
offset, 278 for the number of rows and 279 for its byte count.
Set Compression=1 for uncompressed and 7 for the Hasselblad paired
Huffman stream. Preserve capture, calibration and preview tags from
the source, including unknown tags and private records. Rebuild offsets
for relocated IFDs, strips and out-of-line metadata. Keep raw values in
the caller's sensor domain. For a fresh capture include actual
black, white and as-shot neutral values when provided.

LibRaw reads uncompressed words in the TIFF byte order. The tested
RawSpeed 3FR path always loads uncompressed words little-endian, so
a big-endian uncompressed FFF and a little-endian generic 3FR are
different compatibility profiles. RawSpeed reads both TIFF byte orders
for compressed predictor 1. Its TIFF byte order has no effect on the
word order of compressed entropy data. The old CFV and CF132 3FR files
use a 218-pixel-wide RGB preview, one decompressed-size strip count and
a strip whose real end is the end of the file. To reproduce an original
producer, retain its original count convention. The new fixtures use
the actual payload length and are accepted by LibRaw.

## Paired-Huffman writer

Use one full-height compressed strip for the verified profiles, with
even width. Write SOI, SOF3, DHT and SOS using big-endian JPEG marker
lengths. The SOF3 payload has precision 16, actual height and width,
one frame component, sampling 1 × 1 and quantizer selector 0. Keep
the component identifier consistent in SOS. The native CFV and CF132
files put one extra `FF` fill byte immediately after the SOF3 payload.
Use it before the next marker. LibRaw's non-DNG header reader skips
one byte when the SOF3 payload length is 9; without the fill byte it
accepted the TIFF geometry but returned zero samples for this test
profile. RawSpeed recognizes the marker fill as well.

Use a DC canonical Huffman table for categories 0 through 16. The
verified fixed test table assigns all 17 symbols in numerical order
at length 5, with every other code-length count zero. The actual
camera table uses variable lengths. A writer may choose a table
optimized for the differences, provided the table and bitstream
agree. Use DC selector 0, AC selector 0, spectral end 0, point transform 0
and no restart interval. Predictor 1 is the checked interoperable choice
for RawSpeed and LibRaw. In LibRaw, predictors 0–8 use the same horizontal
recurrence and predictor 11 adds the vertical correction below.

At each row maintain an integer predictor for each column parity.
Initialize both to 32768. At each pair after the first, the starting
value for column x is the terminal value at x−2 of the current row.
For predictor 11 at rows y ≥ 2, add the terminal value at (x,y−2)
divided by two minus the terminal value at (x−2,y−2) divided by two,
with each division truncated toward zero. Apply no vertical
correction at the first pair. Keep the untruncated integer predictor
until the row no longer participates in prediction. A native offset
such as LibRaw's H4D-60 adjustment belongs to a separately verified
model profile.

For one exposure, choose the signed modular difference in
[−32768,32767] from the starting predictor to the desired 16-bit
sample. Category is the bit length of the difference magnitude.
A zero difference consumes no additional bits. A negative value of
category c other than the special value below is written as
`difference + (2^c - 1)`. Nonnegative differences use their value
directly. Category 16 with all sixteen payload bits set represents
−32768. Do not emit that payload for +65535.

For multiple exposures, process all exposure targets for the first
column and then all targets for the second column, before moving
to the next pair. For each column, add the exposure differences
cumulatively. The native predictor retains the terminal pre-shift
value of the last exposure. The decoded physical sample is the
cumulative value shifted right once and then cast to an unsigned
16-bit word. The verified fixture uses `sample << 1`
as the target for each exposure. A writer claiming larger ranges
must account for the unused low bit and the reserved category-16
code when selecting representable cumulative targets. Keep the
physical exposure planes distinct from any fused composite.

Serialize that flattened difference sequence in groups of two.
For each group emit both Huffman category codes, then the payload
bits of the first and second differences in that order. Append bits
most-significant first into 32-bit words. Store each complete word
little-endian regardless of the TIFF endianness. Zero-pad only the
final word and provide lookahead permitted by the strip extent.
The checked files add eight zero lookahead bytes. The single-shot
test includes EOI and the four-shot test omits it, matching the
missing-EOI behavior in original multi-shot files. Entropy words
have no JPEG byte stuffing.

### CFA acceptance

The 96 × 80 test uses a 2 × 2 preview with channel bytes 0 through 11,
Make `Hasselblad`, Model `CFV`, DateTime `2026:12:30 10:34:12`,
RGGB phase, black 0, white 65535 and as-shot neutral rational
values (1/2, 1, 3/4). LibRaw reported white balance (2,1,1⅓).

For zero-based exposure s, set sample (x,y) to 0 if
`(x+y) mod 23 = 0`, otherwise `12000 + 789*s + 31*x + 47*y + (x*y) mod 59`.
In the single-shot case replace the first ten values with 0, 65535,
65535, 0, 32767, 32768, 32768, 32767, 65534, 1. This exercises the
signed modular boundary and the special category-16 payload.

| Profile | Little-endian TIFF SHA-256 | Big-endian TIFF SHA-256 |
| --- | --- | --- |
| Compression 1, one exposure | `fabe84ec637c669f6cd4918984ee47b5f0ba3b8fbde5f4056a95204f5d183bd2` | `40da1fb7a6cf1910dae51119cbae7686eb397b6146a17ec7e6aefdd911344026` |
| Predictor 1, one exposure | `a5d1948da29a01cf76885f1d8b600747121b210c036ad6990c49764236ff7999` | `66329ed9688797e19e5602f040e3c792dd5eaa7cf717d53451e60b741cfb9e51` |
| Predictor 11, one exposure | `1657a690ce526cf32ccbaecfb503620bb4494224017f6a0081807d8725b45117` | `763e5e2de6b341bdcf5805772cfde3a30fe0215cd4d1c5cef0b90e06bcc55706` |
| Predictor 1, four exposures | `9e51aeacdde04f2cb2e6f7dc4452ebb0dd849d04ae88f3b1e5a4746e560019cc` | `f2c0e04877731df7cda5c49634105b04cabc9fae03e14c667d66cdf5921eca8d` |
| Predictor 11, four exposures | `d14e800da9b1f9d1ef436148ee5424c60c69f4b773565122b5ddd7e5a31ffcf5` | `5066014f511a77b95ef11d375133480479c3dc4f7155afd433e268c60def366f` |

LibRaw 0.22.3 recovered every sample from all ten files. The
single-exposure little-endian 16-bit word SHA-256 is
`ca2cc9b662981e7da182ed96ec66821c9bbe7a2de5cb78a881b511aee623702d`.
The four exposure hashes in their original order are below.

- `b9663b0fcd2d4923282d840f03ad7ca4c57e4cbe642c2ebf19532f9de572ae8c`
- `d8760c3940f6eab299fb3dfb81b17594175d63d2da977881e9b0676f8eb94df5`
- `82f2f3c0c94b0868f128da6d77e432ecd907a086027ff9dd86bce1f67709aa2c`
- `cf66f697a3f37068d84755556820e2cf2193cb0ace95ea67ad23efe67da5d6b4`

RawSpeed at `e45d1091f5ed56d8a1485a29d49cc5300af1cfe6` matched both
predictor 1 single-exposure files and the little-endian uncompressed file.
Its SOS parser rejects predictor 11. A further 80-case LibRaw sweep
combined predictors 0–8 and 11, shot counts 1–4 and both byte orders.
Every one-, two- and four-exposure fixture decoded exactly in all ten
predictor modes. LibRaw rejected the three- and six-exposure probes as
unsupported files. Other shot counts, native multi-shot composite layouts
and exact model-derived calibration need further producer examples.

The public [CFV and CF132 3FR originals](https://www.rawsamples.ch/index.php/en/hasselblad)
confirm the extra SOF3 fill byte and the uncompressed-size count convention.
The 4096 × 4096 CFV file has SHA-256
`f7c0f941bd542ec638073bfa9febdc4efa01f4a4855d73c5d9218b975d1de91a`.
The 4096 × 5456 CF132 file has SHA-256
`f859bc7f68692a9326e053156ba6374d3677331396d840184822c8667462a799`.

## Ixpress private TIFF profiles

Use tag 46275 (`kRawData`) for the original sensor bytes. The
classic geometry record is 46274 (`kRawDataHeader`) with geometry at
byte 40. The alternate geometry record is 46279 (`kTagSourceInfo`)
with geometry at byte 78. FlexColor 4.8.9.1's tag-name registry
confirms those names. Its payload reader at image address
`0x7033df30` requests tag 46275 and divides the byte count by two
for a count of raw words.

Relative to the geometry start, write width, height, left, right, top
and bottom as six TIFF-order LONGs. Only the low three bits of each
border are interpreted in this profile. Store three FLOAT multipliers
at relative offsets 76, 80 and 84. The TIFF-order orientation word is
at relative offset 202. Fresh fixtures use minimum record lengths
244 and 282 bytes, respectively. Keep the original geometry record
and its other private fields on rewrite.

For a CFA file write the complete unrotated 16-bit sensor, including
the margins. With 46274 use normal ascending TIFF tag order in the
checked CFA profile. With 46279 put 46275 before the geometry entry.
LibRaw's alternate geometry handler has to see the raw byte count
first. For a new three-channel RGB16 file prefer the ascending
46275/46279 pair. The active-area byte count (width × height × 6)
selects RGB, and the payload contains tightly interleaved R, G, B
words in TIFF byte order. A set orientation bit 7 swaps the active
RGB dimensions, so supply the RGB plane in the final stored row order.
The 46274 branch can also read RGB if 46275 precedes it. Such a
fixture needs nonascending directory entries, so preserve that order
when reading or copying an existing file that uses it.

Twelve fresh Ixpress files use both TIFF byte orders, both geometry
tags, and CFA plus unrotated and rotated RGB. Geometry is 96 × 80
with borders left 3, right 1, top 2, bottom 2. RGB geometry is 92 × 76
or 76 × 92. Read-back uses the complete sensor plane, since LibRaw can
adjust the visible CFA width for alignment. Multipliers are 1.5, 1,
and 1.25. For zero-based x,y and channel c, a stored value is
`120 + 31*x + 47*y + 967*c`. LibRaw recovered every word for
every combination. The little-endian scene hashes are as follows.

| Profile | Sample SHA-256 |
| --- | --- |
| CFA, 96 × 80 | `73f8f8177dbd2456ef61fbb5a6eaf1d845d47435122497a0cefc5b8336c6b0a6` |
| RGB, 92 × 76 | `7a8271917adb48d080455d41b60870577caa3e585b520e00d4b1b61e3e1f3f04` |
| RGB, 76 × 92 | `6187c230b75a6c8daad622c23b358a9536378d60ebeb0b3ff5e2122735a641e5` |

The [archived FlexColor 4.8.9.1 distribution](https://archive.org/details/flexcolor-4.8.9.1-windows)
contains `FlexColor.dll`, SHA-256
`429d3992ec6315b1cfc1a474f22e87010fefdac6eeb48483e5eceab05c79a2e4`.
Its tag constants and read path corroborate the private payload and
geometry roles. Full FlexColor or Phocus acceptance of a newly
authored capture and original tagged Ixpress FFF samples remain open.

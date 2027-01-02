# Kodak raw sensor decoding (#610)

## Scope and provenance

Read-only sensor decoding within CameraRaw, not a new format registration. The issue's writing exclusion takes precedence over its generic title and writer checklist; DC25/K25 is already a separate format. The existing generic CameraRaw writer is unchanged and does not create camera-native Kodak streams.

Sourcing rung 1: LibRaw `src/decoders/kodak_decoders.cpp`, `src/metadata/tiff.cpp`, `src/metadata/kodak.cpp`, `src/metadata/identify.cpp` (LGPL-2.1 / CDDL, LGPL option); RawSpeed `KodakDecompressor.cpp`, `DcrDecoder.cpp`, `DcsDecoder.cpp`, `KdcDecoder.cpp`, `TiffTag.h` (LGPL-2-or-later). No published normative Kodak bitstream specification was located. See https://exiftool.org/TagNames/Kodak.html for corroborating tag descriptions.

## Container and sensor behavior

* TIFF byte order controls integer metadata and the packed absolute 65000 words; compressed differences have their own fixed byte order. Identify via Kodak Make and raw-specific compression, model or private tags, not extension or TIFF magic alone. Do not claim ordinary TIFF photographs with Kodak EXIF.
* 65000 selects CFA for PhotometricInterpretation 32803, RGB for 2, YCbCr for 6. Raw CFA rows split into 256-pixel segments; RGB into 256-pixel segments of three differences per pixel; YCbCr into 128-pixel segments across two rows. Reset predictors at each segment. Round difference count up to a multiple of four. Each header byte supplies two lengths, low nibble first. A length above 12 signals packed absolute fallback: groups of six TIFF-endian 16-bit words store six low twelve-bit values and two twelve-bit values from their high nibbles. Otherwise lengths select JPEG sign-extended differences; a segment with count mod 8 = 4 begins with a big-endian 16-bit reservoir, then refill in swapped-byte 32-bit groups (byte positions 1,0,3,2) and consume low bits first. CFA uses two alternating accumulators; RGB three. YCbCr uses two independent luma accumulators (one per row) and accumulated shared Cb/Cr for each 2x2 cell; inverse transform G=Y-((Cb+Cr+2)>>2), R=G+Cr, B=G+Cb, clipped to 0..4095 before lookup.
* Kodak IFD at tag 0x8290 contains expansion table 0x090D (1024 or 4096 SHORT values). Apply lookup to CFA (and YCbCr channels) before rendering. Older DCS stores eight-bit CFA indices expanded using GrayResponseCurve (0x0123, 256 SHORTs). Preserve undemosaiced samples; RGB variants are linear three-channel samples. No scaling or black subtraction occurs here.
* DC40/DC50: 768x512 RADC at offsets 1152/19712. Three channels of predictor state, per-four-row six-bit multipliers, adaptive prefix trees, reversed paired-column prediction, run tokens and absolute tokens; apply the reference piecewise linear curve to the reconstructed mosaic. Use the Kodak Bayer phase G R / B G.
* DC120: 848x976, row rotation (row * [162,192,187,92][row%4] + [0,636,424,212][row%4]) modulo 848. Compression 7 instead stores a byte-pair-swapped JPEG, 848x488, whose RGB output is remapped onto two mosaic rows: G doubled at alternating green positions, sum adjacent R and B at corresponding red/blue positions. The sensor retains stored (non-square) geometry.
* EasyShare KDC uses private IFD 0xFE00 and width/height 0xFA13/0xFA14, offset array 0xFD04 elements 4 and 12 summed, packed MSB-first twelve-bit CFA. Honor the known EasyShare offset correction (0x15000 or 0x17000). Kodak P series supplies CFA via 0xFD09. Parse declared CFA where available, otherwise use reference default phase.
* DCS 520C/560C and kin: CFA (photometric 32803) strip in lossless JPEG (compression 7); rows of all components side by side fill the mosaic row by row, each sample expanded through the Kodak IFD's 0x090D table, else the sensor directory's GrayResponseCurve.
* Eight-bit DCS strips are claimed only for the bodies LibRaw decodes that way (model DCS…, EOSDCS…, NC2000…, EOS D2000…, EOS D6000…); NC2000, EOSDCS and DCS4 bodies mask two columns each side (crop left 2, width − 4). Any other eight-bit TIFF with a Kodak Make stays an ordinary TIFF.
* Expansion tables follow LibRaw's linear_table: values beyond the table repeat its last entry. Samples are LibRaw's raw_image: the whole stored raster after the curve, before black subtraction or scaling. White level: the curve at 0xFFF (65000, lossless JPEG), at 0xFF (eight-bit), 0x3FFF (RADC), 0xFF (DC120), 0x1FE (DC120 JPEG), 0xFFF (packed, RGB).
* Detection: a file whose 64-byte prefix says TIFF is re-examined over its first MiB, so a Kodak raw on disk is CameraRaw for DetectFromFile as it is for Read.
* Reject unsupported raw-specific layouts by name, never silently decode a claimed corrupt sensor as an embedded preview. Bound all directory traversal, geometry and payload reads. Header-only image info must report the same rendered geometry and codec as full decode. No maker-native writer or new external dependency.

## Observable behaviors

* Given TIFF Kodak CFA 65000 with known lengths and differences, when reading the sensor, then alternating cumulative values match the expected mosaic, including negative differences and segment reset.
* Given an expansion table, when samples decode, then exactly the indexed values are returned; packed absolute blocks bypass predictors.
* Given a Kodak legacy row or twelve-bit packed KDC stream, when decoded, then rotation/unpacking reconstructs exact samples.
* Given RGB or 2x2 YCbCr Kodak 65000, when decoded, then each pixel has three channels with the reference reconstruction.
* Given a real Kodak raw corpus configured in CAMERA_RAW_CORPUS and LibRaw's `unprocessed_raw -T`, when reading a supported mosaic file, compare every stored sample and dimensions with the oracle. The DC120 JPEG variant matched LibRaw built with libjpeg bit for bit on the one sample at hand; other encoders' files may differ by IDCT rounding.
* Given truncated or invalid lengths, pointers, geometry, or out-of-range reconstructed values, refuse with a descriptive exception, not a zero-filled image.
* Given a supported raw header, when detecting/loading/reading image info, then use CameraRaw and the sensor path; ordinary JPEG/PNG/BMP are not Kodak raw.

## Verification limits

Verified sample for sample against LibRaw 0.22 (commit 2dba476, `unprocessed_raw -T`, built with libjpeg) on 19 files from raw.pixls.us: DCS760C, DCS Pro 14N, DCS Pro 14nx, DCS Pro SLR/c and SLR/n (65000); EasyShare Z981, Z990, Z1015 IS, P712, P880 (packed); DC120 raw and JPEG, DC50 (RADC); EOS DCS 3C, EOS DCS 1, DCS460D (eight-bit); DCS520C, DCS560C (lossless JPEG). No sample of the RGB or YCbCr 65000 variants, the DC40, or the DC2x, C330/C603 and 12MP bodies was available; the 65000 RGB/YCbCr paths rest on the port and synthetic cases, the others are not decoded.

Synthetic fixtures establish bit-level cases; real-camera corpus and LibRaw verification are separate. Unverified models, camera-specific calibration, and any unsupported variants must be recorded explicitly rather than represented as full parity.

## DC50 and DC120 camera-native authoring

The DC50 and DC120 V1.x `.kdc` carriers are big-endian Classic TIFF with
one RGB preview, one sensor strip, and one private Kodak directory. The
following profiles are backed by eight original DC50 files and twelve
original DC120 files. All original and authored strips were compared
sample for sample between LibRaw 0.22.3 and `CameraRawReader.ReadSensor`.
The camera-native writer is a separate capability from generic CameraRaw
export. [Kodak DC50 corpus](https://github.com/thorsted/digicam_corpus/tree/5a2e75001373095357bad33c5eac1086d0880d51/Kodak/DC50),
[Kodak DC120 corpus](https://github.com/thorsted/digicam_corpus/tree/5a2e75001373095357bad33c5eac1086d0880d51/Kodak/DC120),
[RAW-Samples Kodak originals](https://rawsamples.ch/index.php/en/kodak),
[LibRaw Kodak decoders](https://github.com/LibRaw/LibRaw/blob/0.22.3/src/decoders/kodak_decoders.cpp).

### TIFF layout and both previews

Start with `4D 4D 00 2A 00 00 00 08`. The three directory lists have
ascending tag IDs and zero next-directory offsets. Their value offsets
are relative to byte zero. Keep the listed positions for camera-profile
output. `kdc2tiff` 0.35 recognizes DC120 by `DC120` at absolute `0x01DC`
and also requires the SubIFD at `0x0288`. The tested modern raw readers
also accepted regenerated metadata at relocated TIFF offsets. Raw strips
end at EOF in all twenty originals.

| Field | DC50 | DC120 |
| --- | --- | --- |
| IFD0 offset and count | `0x0008`, 34 entries | `0x0008`, 35 entries |
| First out-of-line IFD0 value | `0x01A6` | `0x01B2` |
| Model string offset | `0x01CA` | `0x01D6` |
| Sensor SubIFD offset and count | `0x0270`, 20 entries | `0x0288`, 19 entries |
| First out-of-line SubIFD value | `0x0366` | `0x0372` |
| Kodak IFD offset and count | `0x048C`, six entries | `0x03EA`, eight entries |
| First out-of-line Kodak IFD value | `0x04DA` | `0x0450` |
| First byte after directory values | `0x04F2` | `0x04A4` |
| RGB preview offset and length | `0x0500`, 18,432 bytes | `0x0500`, 14,400 bytes |
| RGB preview geometry | 96 × 64 | 80 × 60 |
| Sensor strip offset | `0x4D00` (19,712) | `0x3D40` (15,680) |
| Sensor IFD logical geometry | 756 × 504 | 1280 × 960 |
| Physical mosaic geometry | 768 × 512 | 848 × 976 |

Emit one chunky RGB strip for the preview. From the top row onward,
write `R,G,B` bytes for each pixel, left to right with no row padding.
The full-resolution strip starts immediately after the preview. IFD0
`0x0111` and `0x0117` give the preview range, and the same tags in the
sensor SubIFD give the sensor range. Recompute the sensor `0x0117` on
any new payload. Reproduce the original gap bytes when editing a file.
Zero-fill uncovered metadata bytes when generating the checked profile.

| Tags common to IFD0 and sensor SubIFD | TIFF type and values |
| --- | --- |
| `00FE`, `0100`, `0101` | LONG subfile type 1 for preview or 0 for sensor. Width and height are logical SHORT values. |
| `0102`, `0103`, `0106` | SHORT bit depth `[8,8,8]` for the preview and `8` for the sensor. Preview compression 1 and photometric 2. Sensor compression below and CFA photometric 32803, including the JPEG carrier. |
| `0111`, `0117` | LONG strip offset and byte count. One strip per directory. |
| `0112` | SHORT TIFF orientation, written in both directories. Values 1, 3 and 6 are covered by originals or authored files. Reorientation metadata leaves stored samples in sensor order. |
| `0115`, `0116` | Samples per pixel and rows per strip. DC50 IFD0 uses LONG `3,64`. DC120 IFD0 uses SHORT `3,60`. Both sensor SubIFDs use SHORT `1` and logical image height. |
| `011A`, `011B`, `011C`, `0128` | X/Y unsigned RATIONAL, planar configuration SHORT 1, units SHORT 2. Preview resolution is 72/1, sensor resolutions 72/1 and 144/1 were observed. |

| IFD0-only tags | Type, semantics and checked positions |
| --- | --- |
| `010E` | ASCII[8] picture description. `DC` + four digits + `S`, `M` or `L` and NUL on DC50, `P` + six digits and NUL on DC120. Value offsets `0x01AC` and `0x01B8`. |
| `010F`, `0110` | ASCII make and model. Make `Eastman Kodak Company` with one NUL at `0x01B4`/`0x01C0`. Model `Kodak Digital Science DC50 Zoom Camera` with two NULs at `0x01CA`, or `Kodak DC120 ZOOM Digital Camera` with one NUL at `0x01D6`. |
| `0131` | ASCII[18] firmware identification at `0x0202`/`0x0206`. Observed `DC50 Camera V1.1` with two NULs and `DC120 Camera V1.0` or `V1.3` with one NUL. |
| `0132`, `9003` | Modify date and capture date, ASCII[20] `YYYY:MM:DD HH:MM:SS` plus NUL. `0132` at `0x0214`/`0x0218`. The original DC120 also has `9003` at `0x0264`. No timezone is stored in either field. |
| `014A`, `8290` | LONG pointers to the sensor SubIFD and private Kodak directory. |
| `828F`, `8298` | Battery and copyright ASCII[6] and ASCII[33]. Observed battery bytes `46 75 6C 6C 00 00`. Copyright can contain interior NUL and non-NUL trailing bytes. Preserve all 33 bytes on repack. |
| `829A`, `829D`, `9206`, `920A` | Unsigned RATIONAL exposure time in seconds, f-number, subject distance in metres and focal length in millimetres. Carry raw numerator/denominator pairs. |
| `8822`, `882B`, `9209`, `9211`, `9217` | SHORT exposure program, self-timer, flash flags, image number and sensing method. Preserve values independently of the picture name. |
| `9216` | BYTE[4] TIFF/EP version, `00 09 00 00` on the checked DC50 and `01 00 00 00` on DC120. |

The sensor-only tags `0x828D` and `0x828E` are SHORT[2] `[2,2]` and
BYTE[4] `[1,0,2,1]`, respectively, corresponding to GR/BG. Tag `0x9102`
is an unsigned RATIONAL quality selector with denominator 100 in every
original. Store the original integer numerator and denominator, keeping
the fraction unreduced. Tag `0x9218` holds twelve signed RATIONALs for
color calibration. Keep the supplied pairs, including each denominator.
The DC50 also has UNDEFINED[174] at tag `0x8291` and absolute offset
`0x0376`. It has two observed values, with zero-based bytes 1 and 173
set to `01 05` in Good/Better and `02 06` in Best. All other bytes match.
Use capture-supplied calibration or a matching known template. The
meaning of the remaining `0x8291` bytes is open.

The Kodak directory uses BYTE[4] `0x0000` for version, BYTE[1] `0x0002`
and `0x0005` for two observed zero flags, and unsigned RATIONAL
`0x0001`, `0x0003`, `0x0004` for exposure-related quantities. ExifTool
identifies `0x0003` as ExposureValue. The checked DC120 also carries
LONG[12] `0x0006` and LONG[3] `0x0007`; retain their complete values.
The observed Kodak versions are `[1,0,0,0]` on DC50 and `[1,1,0,0]` on
DC120. Keep opaque camera metadata separate from user-editable fields.
[ExifTool Kodak tag names](https://exiftool.org/TagNames/Kodak.html).

### DC50 RADC authoring

Store compression `32867` (`0x8063`) for all three settings. The quality
numerator selects the absolute-token lattice. Read the numerator itself,
so `243/100` selects the six-bit lattice even though its decimal value
is 2.43. The setting is independent of the actual compressed byte count.

| Camera setting | Name suffix | `0x9102` pair | Absolute bits | Reconstructed absolute before multiplication |
| --- | --- | --- | ---: | --- |
| Good | `S` | 72/100 | 5 | `8*q+4` |
| Better | `M` | 152/100 | 5 | `8*q+4` |
| Best | `L` | 243/100 | 6 | `4*q+2` |

Use the [RADC plane, predictor, prefix and inverse authoring rules](../../QuickTake/SPEC.md#kodak-radc-picture-encoding)
with all 768 physical columns and 512 physical rows. There are 128
four-row groups, each with four plane passes of 192 two-column blocks.
A token 8 consumes four unsigned indices of the selected width. Zero-pad
only the final partial byte. The eight native strips have two to seven
zero tail bits and no extra bytes. The view geometry in the SubIFD is
separate from the physical dimensions used by the coder. Kodak describes
Good and Better as equivalent to the DC40 Low and High settings. The
known DC40 raw offset of 1152 is a reader rule and the rest of the DC40
carrier needs its own native specimen. [Kodak DC50 FAQ](https://www.slac.stanford.edu/grp/ad/misc/kodak%20dc50/DC50_FAQ.pdf#page=1).

To regenerate the large mixed fixtures, use the mixed recipe in the
QuickTake RADC specification, including its initial trees, residuals and
run/drift sequence. In six-bit mode double the five-bit absolute index
and add `(x+3*y)%2`, where x and y address the physical mosaic. In the
absolute-only fixture use the same six-bit index and the multiplier
`1+(groupIndex+7+11*c)%63`. For the compact fixture use all multipliers
16. In every pass write tree zero once, followed by 23 lengths of nine
and a final length of eight. Each eight-block group uses four drift
symbols of zero. The physical raster is constant after linearization.

The DC50 fixtures used `DC0010S`, `DC0011M`, and `DC0012L` for the
respective directory values. In both camera families the authored preview
uses `R=(3*x+y)%256`, `G=(x+5*y)%256`, and `B=(2*x+3*y)%256`. The DC50
metadata edits set description `DC0042S`, `DC0042M` or `DC0042L`, modify
date `2001:02:03 04:05:06`, orientations 6, exposure time 1/125,
f-number 56/10, focal length 50/1, image number 42, and Kodak
ExposureValue 12750/1000. ExifTool 13.70 reported these values and all
three quality numerators from the authored files.

### DC120 rotated rows and JPEG authoring

With compression 1 and selector 800/100, store exactly 827,648 bytes.
For physical sample `(x,y)` in `[0,847] × [0,975]`, let `p=y%4` and
`s=(y*M[p]+A[p])%848`, with `M=[162,192,187,92]` and
`A=[0,636,424,212]`. Put the unsigned eight-bit sample at strip offset
`848*y+(x+s)%848`. Both the sensor and calibration fields belong to the
camera's GR/BG phase.

Compression 7 stores a complete, baseline, 8-bit, 848 × 488 YCbCr JPEG.
The observed JPEGs use 4:2:2 sampling and component identifiers 0, 1, 2.
The physical sensor projection from decoded adjacent RGB pixels `a` and
`b` is `[[2*a.G, a.R+b.R], [a.B+b.B, 2*b.G]]`. An encoder from raw
samples can split R and B across the two input pixels and halve the two
G values before YCbCr conversion and JPEG coding. Quantization, chroma
sharing and rounding make this a lossy profile. An encoder taking a
coded JPEG directly must validate its dimensions, precision and
components before writing it.

| Camera setting | `0x9102` pair | Native JPEG tables to use |
| --- | --- | --- |
| Good | 75/100 | `P003913.KDC` and `P003914.KDC` |
| Better | 125/100 | `P003912.KDC`, `P003915.KDC`, and the RAW-Samples JPEG variant |
| Best | 224/100 | `P003911.KDC` and `P003916.KDC` |
| Uncompressed | 800/100 | Rotated eight-bit rows |

For exact native JPEG framing, emit SOI, four separate DHT segments
with identifiers `01 11 00 10`, two separate DQT segments with IDs `01
00`, SOF0, SOS, entropy data, then EOI. No APP or comment segment appears
in the checked profile. The SOF0 payload is
`08 01 E8 03 50 03 00 21 00 01 11 01 02 11 01`, and SOS payload is
`03 00 00 01 11 02 11 00 3F 00`. The two DHT DC segment lengths are 31
and the two AC lengths are 181, and each DQT length is 67, including
its two-byte length field. The entropy and quantization values differ
between Good, Better and Best. Recover those tables from the named
public carrier by reading offset `0x3D40` and undoing the following
swaps. Originals with the same setting have byte-identical DHT and DQT
records. The authored JPEGs used those exact six records with freshly
coded scan data.

Before writing the JPEG to the strip, append `FF` after EOI if the
stream length is odd. Swap both bytes of every pair from the start of
the padded JPEG, including all markers. The strip starts `D8 FF C4 FF`
in this profile. Set `0x0117` to the padded, swapped length. Seven native
JPEGs show both even and odd pre-swap lengths. A generic encoder's
baseline JPEG with ordinary JPEG markers was also accepted by LibRaw
and the managed reader. Use the native framing for camera-profile output.

The DC120 fixtures use the RAW-Samples uncompressed image or the first
named sample for each quality as metadata and table templates. Edit
both timestamps to `2001:02:03 04:05:06`, both orientations to 3,
description to `P000042`, image number to 42, and Kodak ExposureValue
to 12750/1000. The uncompressed input is
`(7*x+11*y+(x*y)%19)%256`. For the JPEG input use the following samples
on the 848 × 488 RGB lattice, with integer division and
`d=(x+3*y)%7`.

- `R=32+(3*(x/16)+5*(y/16))%176+d`
- `G=28+((x/16)+3*(y/16))%182+d`
- `B=38+(4*(x/16)+(y/16))%173+d`

The native-position fixtures also rendered as full images through
`kdc2tiff` 0.35. That build uses the current libtiff SubIFD offset type
and skips two optional metadata lookups whose calling convention differs
in modern libtiff. The KDC identification, strip decoding and rendering
were exercised with four original examples and all four authored
profiles. [kdc2tiff 0.35 source](https://deb.debian.org/debian/pool/main/k/kdc2tiff/kdc2tiff_0.35.orig.tar.gz).

### Interoperability vectors

The mosaic digest is SHA-256 of little-endian unsigned 16-bit physical
samples in row order before applying orientation. Each authored TIFF
carries fresh preview and sensor pixels. An implementation test should
assert both strip boundaries, recover the full mosaic, check the selected
quality and metadata, and compare the preview bytes independently.

| Fixture | Sensor strip bytes | Mosaic SHA-256 |
| --- | ---: | --- |
| DC50 Good, mixed | 263392 | `86326176065178abb22587912c4f9955f67cc68df5c2bedcb1b1ec250e66d7d0` |
| DC50 Better, mixed | 263392 | `86326176065178abb22587912c4f9955f67cc68df5c2bedcb1b1ec250e66d7d0` |
| DC50 Best, absolute | 332384 | `d22cb515386c8ea0939b78bc39f4cdf99539ff24ca8fa53116092cbad4584bef` |
| DC50 Best, mixed | 307936 | `cfc8ced01898a4321c77e457d263478dde2e7b865abd38014589b81f62afbe8e` |
| DC50 Best, compact | 12704 | `3ab5ba942be5009b8d512ed890c6e278dbb61ddd0406ae06d7c2b49d3d1a6240` |
| DC120 uncompressed | 827648 | `b581b175a5f1b17635819f7cdb42d89a1a7f184d98c932268f088c5f987eb5f7` |
| DC120 Good | 10792 | `d8cf0efdbd486300c8e73007e2111a6e557ba1877967819fe99a502879d8ec93` |
| DC120 Better | 36444 | `f5ea2cb47523168ad56994aba51efb1fd7a0c392ceea63bdc8c9bb4157cb6fdd` |
| DC120 Best | 76682 | `e317aa24c691fbf8e6cabf9438f0038b4e0371351770b71cd9293e7325143d4f` |

The DC50 preview has SHA-256
`52716d0e95a42afee48e166038e768768f7e561c8fbdf4607b063afc8b5589d7`.
The DC120 preview has SHA-256
`4836d7c08eebb3f2e3a9d3d031f54c3ffd4d0aeb94b754412f256e08849d3742`.
The DC120 JPEG fixtures used libjpeg-turbo 3.2.2 with original tables.
Camera firmware rate control and additional calibration semantics remain
open. Acceptance by Kodak PhotoEnhancer and Picture Transfer still needs
a native licensed reference session. The archived DC120 CD contains
both tools, and its `_SETUP.LIB` license restricts disassembly and
decompilation. The evidence here comes from original files and the open
readers. [Archived Kodak DC120 CD](https://archive.org/details/kodakdc120software1997).

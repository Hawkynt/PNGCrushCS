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

# GoPro GPR — implementation specification

## Container and sensor

GPR is TIFF/DNG with Compression = 9 on the full-resolution colour-filter IFD.
Require DNGVersion and a CFA raw IFD; do not identify unrelated TIFF, JPEG, PNG
or BMP files by their extension. Read the DNG directories, calibration, crop and
opcodes through the existing DNG pipeline. VC-5 tiles carry a single-component
rectangular two-by-two Bayer CFA (RGGB or GBRG) in four twelve-bit decorrelated
channels. The tile origin must preserve the CFA phase. Tile dimensions need not
be multiples of the wavelet size: each successive band is ceil-half the preceding
dimension and only the stated dimensions survive reconstruction.

The sensor samples returned by the reader are linear integers, not the coded
logarithmic values. The inverse curve is floor(65535 * (113^(v/4095)-1)/112)
right-shifted by 16 minus the bit width of WhiteLevel, with v clamped to 0..4095.
The DNG renderer develops these samples for the ordinary RGB viewer path.

## VC-5 elementary bitstream

The big-endian marker is 0x56432d35 (VC-5). Each segment has a signed 16-bit
tag and unsigned 16-bit value. Negative tags are optional. The large codeblock
tag 0x6000 holds the 24-bit payload size in four-byte segments. A codeblock
cannot read outside its declared extent. Small optional chunks can be skipped
by their stated lengths; section headers delimit nested segments, not entropy
data. Unknown required syntax must be refused.

The Bayer image-format tag is 4, with pattern 2x2, one component per sample,
four channels and ten bands per channel. Channel and band numbers advance
implicitly where their state tags are absent. Lowpass coefficients are unsigned
MSB-first values of the specified precision; highpass coefficients use the
Annex C codebook with sign bits on nonzero magnitudes, zero runs and a mandatory
end-of-band marker. The signed magnitude is inverse-companded by the cubic
curve and multiplied by quantisation. Reject duplicate bands, invalid runs,
truncated blocks, unsupported geometry and unknown required parameters.

Reconstruct LL and three highpass bands from coarse to fine using Annex A
vertical then horizontal filters; undo the packed prescale in the horizontal
stage before the final divide-by-two. The default twelve-bit prescale is 0,2,2.
Channel values G, RG, BG, GD reconstruct R=G+2*(RG-2048),
B=G+2*(BG-2048), G1=G+(GD-2048), G2=G-(GD-2048). Reorder into the
stated CFA phase and apply the inverse log curve.

## Writer

Write a real Compression 9 DNG tile, never an uncompressed DNG renamed GPR.
Use the inverse of the log curve and Bayer transform, three forward wavelet
levels and Annex C run coding, selecting quantisation for representable
coefficients. The codec is lossy; do not promise exact arbitrary sensor round
trips. A generated tile may use edge replication and a padded even geometry;
the DNG image dimensions and crop remain the original size. CFA input preserves
the sample layout. Standard RGB/grey conversion explicitly synthesizes a
mosaic, rather than pretending to retain a camera's original sensor data.

Emit the Bayer image header before any extension or codeblock. The header has
channel count 4, image dimensions, image format 4, pattern dimensions 2 × 2,
one component per sample and precision 12. The subband count is implicit at
ten. Tag 14 does not occur in the GoPro encoder's header. A required tag 14
is rejected, and an optional tag 14 at that position ends the header before
the remaining Bayer tags. The decoder still accepts files written by the
earlier managed encoder.

## Acceptance behaviour

* Given an independently assembled flat VC-5 Bayer tile, when decoded, then
  all samples match the specified inverse curve.
* Given an incomplete tile or invalid required tag, when decoded, then a
  descriptive exception is raised rather than a partial image.
* Given a calibrated CFA mosaic, when written, then DNG Compression is 9,
  header detection and info agree, the decoded geometry and CFA phase survive,
  and a flat mosaic differs only by log/quantisation rounding.
* Given a managed GPR with Bayer samples in either phase, when `gpr_tools`
  exports its RAW, then the native decoder accepts the tile and the output
  contains the expected little-endian samples. Compare using the output
  precision that GoPro selects for each CFA phase.
* Given ordinary RGB or grey input, when converted to GPR, then the result
  is a developed image with the original geometry.
* Given any unrelated image renamed .gpr, when passed to the GPR reader,
  then it is refused.

## Sourcing and verification

Rung 1: GoPro GPR SDK, https://github.com/gopro/gpr (MIT option), specifically
`vc5_common/codec.h`, `wavelet.c`, `logcurve.c`, `vc5_encoder/encoder.c`
and `forward.c`; RawSpeed's LGPL-2.1-or-later
[VC5Decompressor](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decompressors/VC5Decompressor.cpp)
cross-checks the decoder. Reuse the repository's existing CineForm Annex A/C/F
primitives rather than duplicating their codebook or filters.

Normative: [ST 2073-1:2017](https://pub.smpte.org/doc/st2073-1/20170405-pub/st2073-1-2017.pdf),
[ST 2073-3:2015](https://pub.smpte.org/doc/st2073-3/20150102-pub/st2073-3-2015.pdf);
Part 2 is the RP conformance specification. Camera samples and the external
GoPro SDK are the interoperability targets. Non-identity custom component
transforms, other CFA patterns, multi-layer VC-5 and full preservation of
arbitrary EXIF/XMP/ICC blocks remain unverified.

## GoPro reference comparison

GoPro `gpr_tools` 1.0.0 built on Linux from
[revision 446c736](https://github.com/gopro/gpr/tree/446c736a38fb14f51343605c0780d347dc602f89)
with `GPR_READING=1` and `GPR_WRITING=1`. For each GPR in the SDK's `data/samples`
directory, `gpr_tools -i INPUT.GPR -o OUTPUT.RAW` produced a little-endian `uint16`
Bayer mosaic. Compare that buffer directly with `GprFile.FromSpan(...).Sensor.Samples`.
All six matched in count and used RGGB with WhiteLevel 16383.

| SDK sample | Dimensions | Exact samples | Maximum absolute error |
| --- | ---: | ---: | ---: |
| Fusion `GPBK7066.GPR` | 3104 × 3000 | 9,311,998 / 9,312,000 | 1 |
| Fusion `GPFR7066.GPR` | 3104 × 3000 | 9,309,705 / 9,312,000 | 5 |
| HERO5 `GOPR2657.GPR` | 4000 × 3000 | 12,000,000 / 12,000,000 | 0 |
| HERO6 `GOPR0024.GPR` | 4000 × 3000 | 12,000,000 / 12,000,000 | 0 |
| HERO7 `GOPR9231.GPR` | 4000 × 3000 | 11,999,818 / 12,000,000 | 7 |
| HERO9 `GOPR0002.GPR` | 5568 × 4176 | 23,251,968 / 23,251,968 | 0 |

The same build successfully converted the HERO6 file to DNG, encoded that DNG
back to GPR and decoded the result. The SDK-generated GPR had SHA-256
`9b4e21b691457e03ad09c72f3d06cf8f364308d73aef7c4c9efaeca408f9e2ad` and its
24,000,000-byte decoded mosaic had SHA-256
`60c5055117cf97d32327efffb3c5b176e71c5e8d884ed369f1e1cb13a3b2f10a`.

All five documented RAW input modes were exercised with a 128 × 96 Bayer
mosaic. At coordinates `(x,y)`, the 12-bit input sample is
`900 + (11*x + 17*y + 251*((x&1) + 2*(y&1))) % 2500`. Pack pairs of 12-bit samples
as three little-endian bytes of `first | second << 12`. For the 14-bit vector,
store four times each sample as a little-endian 16-bit word. The CLI input pitch
is 192 bytes for packed inputs and 256 for the word inputs.

| `gpr_tools -x` input | Output | Managed reader compared with GoPro RAW export |
| --- | --- | --- |
| `rggb12`, `rggb12p`, `rggb14` | Identical RGGB GPR files. The GoPro RAW export has 14-bit samples. | 12,288 / 12,288 exact |
| `gbrg12`, `gbrg12p` | Identical GBRG GPR files. The GoPro RAW export has 12-bit samples. | 12,288 / 12,288 exact after shifting the managed samples right by two |

The GoPro RAW export selects its sample precision by CFA phase in these cases.
Both GPR files declare WhiteLevel 16383, and the managed reader returns samples
scaled to that level. The packed and unpacked input layouts are equivalent
within a phase for these vectors. They do not identify separate GPR bitstreams.

The GoPro parser rejected the former managed header's explicit subband count
(required tag 14, value 10) with bitstream syntax error 5. The writer now emits
the channel count before width and height and uses the implicit ten-band count
from the GoPro header. The tool can create a `.RAW` output on a decode error,
so the conformance test checks its diagnostics and compares the sample values.

The GoPro reader uses the TIFF image width as the decoded buffer stride. For a
single padded VC-5 tile, the TIFF image dimensions therefore equal the coded
tile dimensions. DNG ActiveArea gives the input's visible crop in that padded
mosaic. The managed sensor exposes the stored samples, and its crop and the
developed picture exclude the padding. Older managed files with smaller TIFF
image dimensions can still be read.

Given a Bayer mosaic requiring padding, when the GPR is decoded by GoPro, then
the raw export has the stored tile's stride and the actual sensor samples lie
at their original coordinates. The visible crop must retain its input extent.

The GoPro tool decoded four managed gradient mosaics. All stored samples
agreed with the managed reader at the GoPro export precision.
The explicit test uses the same pinned tool as the reader comparison.

| Input geometry and CFA | Stored tile | Active area |
| --- | --- | --- |
| 64 × 48 RGGB | 64 × 48 | 64 × 48 |
| 49 × 51 RGGB | 64 × 64 | 49 × 51 |
| 128 × 96 GBRG | 128 × 96 | 128 × 96 |
| 49 × 51 GBRG | 64 × 64 | 49 × 51 |

The inverse transform rounding differences in Fusion and HERO7 remain open.
The GoPro quantization presets are listed below. Camera metadata and original
multi-tile variants still require external vectors.

## RawSpeed comparison

Reconstruction stores every band as a 16-bit coefficient and clamps the final band to 0..16383
before the Bayer transform, as RawSpeed's VC5Decompressor does. Without the clamp, one sample of
the FUSION back camera's `GPBK1322.GPR` landed one log step away from RawSpeed. The two one-unit
Fusion differences against gpr_tools listed above may come from the same overshoot. The native
recheck covers the managed writer fixtures below.

With the clamp, all 17 GPR files of the raw.pixls.us corpus (HERO5 to HERO11 Black, FUSION front
and back) decode sample for sample identically to RawSpeed's `rstest -c -d` (LGPL, run as a
separate process and never linked). `GprTests.RealGprCorpus_MatchesRawSpeed` checks this when
`CAMERA_RAW_CORPUS` names the corpus.

RawSpeed records prescale shifts for the current channel. The writer places the `0x2800` prescale
tag after each channel number. The repeated tag adds 12 bytes per tile. The reader also accepts
earlier managed files with a shared prescale.

Given managed RGGB or GBRG output with aligned or padded dimensions, when GoPro or RawSpeed
decodes the file, the stored sensor samples match the managed decode at the tool's output
precision. RawSpeed commit `e45d1091f5ed56d8a1485a29d49cc5300af1cfe6` reads these files with their
existing DNG camera metadata. [RawSpeed VC-5 channel parser](https://github.com/darktable-org/rawspeed/blob/e45d1091f5ed56d8a1485a29d49cc5300af1cfe6/src/librawspeed/decompressors/VC5Decompressor.cpp).

## GoPro quantization presets

GoPro's GPR API chooses Film Scan 1 by default and Medium when fast encoding
is set. Its lower-level VC-5 API exposes six profiles. All six were encoded
with the 128 × 96 reference mosaic above in all five documented input
packings. For each profile the nine highpass quantization values were the
same in every channel and input packing, in VC-5 subband order.

| Profile | Highpass quantization values |
| --- | --- |
| Low | 24, 24, 12, 64, 64, 48, 512, 512, 768 |
| Medium | 24, 24, 12, 48, 48, 32, 256, 256, 384 |
| High | 24, 24, 12, 32, 32, 24, 128, 128, 192 |
| Film Scan 1 | 24, 24, 12, 24, 24, 12, 96, 96, 144 |
| Film Scan X | 24, 24, 12, 24, 24, 12, 64, 64, 96 |
| Film Scan 2 | 24, 24, 12, 24, 24, 12, 32, 32, 48 |

The native lowpass samples are encoded separately at the lowpass precision;
the quantization tag can carry over from the previous highpass block.
Managed writing currently selects per-band quantization automatically.
[GoPro VC-5 encoder](https://github.com/gopro/gpr/blob/446c736/source/lib/vc5_encoder/vc5_encoder.c).

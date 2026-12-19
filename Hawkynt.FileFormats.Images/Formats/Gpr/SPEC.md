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

## Acceptance behaviour

* Given an independently assembled flat VC-5 Bayer tile, when decoded, then
  all samples match the specified inverse curve.
* Given an incomplete tile or invalid required tag, when decoded, then a
  descriptive exception is raised rather than a partial image.
* Given a calibrated CFA mosaic, when written, then DNG Compression is 9,
  header detection and info agree, the decoded geometry and CFA phase survive,
  and a flat mosaic differs only by log/quantisation rounding.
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
Part 2 is the RP conformance specification. GoPro's gpr_tools are not built or run here.

Reconstruction stores every band as a 16-bit coefficient and clamps the final band to 0..16383
before the Bayer transform, as RawSpeed does; without the clamp one sample of the FUSION back
camera's file landed one log step away.

## Verification

The interoperability oracle is RawSpeed's `rstest -d` (LGPL, run and never linked); LibRaw refuses
Compression 9 unless built with GoPro's SDK. All 17 GPR files of the raw.pixls.us corpus (HERO5 to
HERO11 Black and FUSION front/back) decode sample for sample identically to RawSpeed
(`GprTests.RealGprCorpus_MatchesRawSpeed`, run with `CAMERA_RAW_CORPUS`). A GPR written by our
encoder is decoded by RawSpeed to exactly the samples our decoder reads
(`GprTests.WrittenGpr_IsDecodedIdenticallyByRawSpeed`); written files carry Make `GoPro`, which
RawSpeed needs to identify a DNG, and repeat the prescale tag per channel, where RawSpeed files it.

Not supported: non-identity component transforms, other CFA patterns, multi-layer VC-5 and full
preservation of arbitrary EXIF/XMP/ICC blocks.

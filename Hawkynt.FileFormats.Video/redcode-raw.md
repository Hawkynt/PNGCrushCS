# REDCODE RAW reconstruction — scope and contract

Issue [#1554](https://github.com/Hawkynt/PNGCrushCS/issues/1554). This is a partial, unregistered implementation of the published green-average-subtraction (GAS) reconstruction stage, not a REDCODE packet decoder.

## Evidence and sourcing

Sourcing rung 3: RED's [Benefits & Evolution of REDCODE RAW](https://docs.red.com/955-0179/REV-B/Benefits%20%26%20Evolution%20of%20REDCODE%20RAW.pdf), pp. 1 and 3, describes splitting the Bayer quad, pre-emphasis, decorrelation and compression; it also confirms the move from wavelet to DCT with KOMODO. RED's published patent application [US20190124302A1](https://patents.google.com/patent/US20190124302A1/en), figures 17–21 and the GAS Calculation, GAS at Bayer Borders and De-GAS sections, specifies several possible predictor arrangements and a sixteen-bit arithmetic embodiment. The following contract selects one explicitly described combination; it does not assert which camera or firmware uses it. No external implementation code is copied, and no dependency is added. No compatible REDCODE decoder source or usable packet specification was identified (rungs 1/2); FFmpeg's LGPL R3D demuxer forwards the payload to JPEG 2000, not a REDCODE-specific decoder. The existing managed JPEG 2000 implementation is a potential building block, not evidence that RED packets are standard J2K.

[MultimediaWiki](https://wiki.multimedia.cx/index.php/REDCode) describes the RGGB arrangement. The [R3D SDK](https://www.reddigitalcinema.com/download/r3d-sdk) is a proprietary external reference, not a managed dependency. The [sample archive](https://samples.ffmpeg.org/r3d/) lists RED ONE build 12/16 and a later sample, but camera packets and SDK output were not examined here.

## Domain contract

Given four already decompressed, unsigned 16-bit planes of exactly width/2 × height/2 elements in raster order, with red and blue residuals, unchanged green on the red row (G1), and green residual on the blue row (G2), reconstruct the patent's four-neighbour, half-scaled, offset residual embodiment. The full dimensions must be positive and even. The arguments are semantic planes, **not** a claim about their on-wire order or precision. Only RGGB is in this contract. Other predictor variants and phases are not inferred.

- Reconstruct G2 from the floor of the mean of the four diagonal G1 samples; then reconstruct R and B from the floor of the mean of their four immediately adjacent reconstructed green sites.
- Mirror missing neighbours across the sensor edge (coordinate -1 maps to 1, coordinate length maps to length-2). This preserves Bayer parity, including a single 2×2 cell.
- Invert each residual as 2 × residual + predictor − 65536. For this isolated stage, saturate to [0, 65535] before using G2 as a predictor or returning a sample. Saturation is the implementation's explicit policy for out-of-range reconstructed values; it is not a measured RED SDK behavior.
- Output a new row-major ushort mosaic in the GAS input domain (potentially pre-emphasized), not a linear sensor image or display RGB. Do not shift, average the two greens together, or change the supplied planes.
- Reject invalid geometry, a raster exceeding the managed array length limit, or mismatched plane lengths before allocating the output.

A separate conversion accepts that reconstructed mosaic and an explicitly supplied inverse pre-emphasis lookup table of 65536 ushort entries, returning the existing RawImage Cfa16 format, RGGB, at 12 or 16 bits, little-endian and right-justified. Reject invalid dimensions, lengths, depth and lookup values outside the declared precision. Do not assume an identity curve, invent camera calibration or label pre-emphasized values as linear.

## Observable behavior

- Given one cell with G1=1000 and R/G2/B residuals 32818/32868/32918, when reconstructed, then the mosaic is [1200, 1000, 1200, 1400]. (R/B predictor is 1100.)
- Given a spatially varying 4×4 mosaic, when reconstructed, then G2 uses diagonal G1 and R/B use axial reconstructed greens, with mirrored edges, not merely the other samples of the same quad.
- Given extreme residuals, when reconstructed, then results saturate and G1 remains unchanged.
- Given malformed geometry or incomplete planes, when reconstructed, then reject before allocating.
- Given a caller-supplied inverse curve and 12/16-bit output depth, when converting, then preserve mapped values and RGGB metadata; reject a missing or invalid curve.

## Remaining scope / verification

Packet framing and entropy decoding (modified wavelet and DCT), camera-specific inverse pre-emphasis and predictor selection, actual plane layout and precision, HDRx exposure routing, camera metadata, and calibrated IPP2 rendering are not implemented. Proprietary writing is outside the issue's explicit decode-only writing scope. No codec or container registration, viewer support, or oracle claim is added. Keep #1554 and the missing-format entry until real packet decoding is demonstrated. Synthetic arithmetic vectors only; RED SDK/REDline, real clips, interoperability, build and test execution remain to be verified.

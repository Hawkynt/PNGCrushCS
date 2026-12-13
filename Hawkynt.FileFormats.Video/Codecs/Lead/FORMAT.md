# LEAD MCMP (LEAD/lead)

Derived from [FFmpeg leaddec.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/leaddec.c), [leaddata.h](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/leaddata.h) and JPEG Annex K tables. The [vendor documentation](https://www.leadtools.com/help/sdk/v22/multimedia/filters/lead-mcmp-mjpeg-codec-2-0.html) describes the product, not its bitstream. Rung 1, LGPL-2.1-or-later.

AVI supplies the dimensions and FourCC. Each independent picture begins with eight bytes: four opaque bytes, a little-endian 16-bit mode and a little-endian 16-bit quantizer. The remainder is XORed with 0x80; after undoing that operation discard a zero immediately following 0xff. Read bits MSB first. DC predictors start at zero per component per picture, including across fields. Fixed LEAD Huffman lengths and JPEG Annex K symbol order define the codes. Each block contains a DC difference and JPEG-style AC run/category symbols in zigzag order, with EOB and ZRL. Signed magnitudes use JPEG complement coding. Quantization is clamp(q * JPEG matrix entry / 50, 2, 32767). Dequantized coefficients use signed 16-bit arithmetic, DC has a 1024 offset before IDCT; clip reconstructed samples to 0..255.

| Mode | Block layout |
| --- | --- |
| 0x1000 | 16x16 progressive 4:2:0, Y Y Y Y Cb Cr |
| 0x1006 | same in two fields, alternating output lines |
| 0x0006, 0x8000 | 4:2:0, two Y blocks with vertically duplicated samples, Cb Cr; both use luma quantization for chroma as the reference does |
| 0x2000 | progressive 4:4:4, 8x8 Y Cb Cr |
| 0x2006 | 4:4:4 in two fields |
| 0x0000 | special overlapping chroma layout: 16x8 groups, Y Y Cb Cr, chroma advances four lines per group, luma quantization throughout |

Progressive edges are cropped to dimensions; incomplete field grids and partial mode-zero groups are refused rather than exposing undefined pixels. Empty packets yield no new picture. Invalid modes, incomplete codes, impossible dimensions and AC runs crossing a block are refused. A zero-dimension stream cannot produce an image.

Given a supported header and neutral DC/EOB blocks, when decoded, then every plane sample is 128 in the stated grid. Given a truncated packet or unknown mode, when decoded, then it is rejected. Given an empty packet, no new picture is returned. Given a planar 4:4:4 source, the optional writer can use mode 0x2000, quantizer 1, edge replication, forward DCT and the same entropy codes; output is lossy and independent per picture.

Reference IDCT rounding, corpus comparison and AVI writer interoperability must be measured independently; a synthetic round trip alone does not establish conformance.

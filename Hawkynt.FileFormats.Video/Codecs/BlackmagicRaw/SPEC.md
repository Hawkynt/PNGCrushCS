# Blackmagic RAW packet decoding (#1552)

## Sources and scope

- [FFmpeg decoder proposal, 15 April 2025](https://ffmpeg.org/pipermail/ffmpeg-devel/2025-April/342224.html), Paul B Mahol and Lynne, LGPL-2.1-or-later.
- [braw-pack sensor-plane implementation](https://github.com/yratof/braw-pack/blob/main/internal/core/planes.go) and [code tables](https://github.com/yratof/braw-pack/blob/main/internal/core/tables.go), LGPL-2.1-or-later (Paul B Mahol, Lynne, Laurent Chicoine).
- [Blackmagic RAW SDK](https://www.blackmagicdesign.com/developer/products/braw) and [camera-original sample gallery](https://www.blackmagicdesign.com/products/blackmagicpocketcinemacamera/gallery): prospective independent development and quality-mode checks. Download rights do not imply redistribution rights.
- [Librempeg](https://github.com/librempeg/librempeg/blob/master/libavcodec/braw.c), GPL-3.0-or-later at time of inspection, oracle only. Its quantisation and RGB reconstruction differ from the FFmpeg proposal; equivalence is not assumed.

The scope of this increment is a pure managed, intra-only packet decoder for the documented versions 1 and 2, yielding a right-aligned 12-bit RGGB mosaic (Cfa16), following the FFmpeg proposal's CFA channel placement. It is not a vendor-developed RGB image. Sensor calibration, camera-specific CFA phase/offset interpretation, frame metadata fields, sidecars and Gen 4/5 development remain unimplemented; no generic RGB conversion is advertised as the vendor colour science. The issue's writing scope says decode only; no encoder is registered. BRAW container support is separately tracked by #1551; generic QuickTime packet demux is reused when possible.

## Packet layout

All numeric fields are big-endian. The supported layout has a 256-byte metadata box: size at 0, ASCII bmdf at 4. At 0x100 the ASCII braw marker precedes a 32-bit picture length (including its eight-byte header), then version, base quantisation scale, tile column count, tile row count, 16-bit width, height, nominal tile height. DC quantisation floors are at picture-relative 0x20 and 0x22. Column widths begin at picture-relative 0x40; they must fit before the offset table at absolute 0x180. Tile offsets are relative to the picture marker, in column-major order, and strictly increasing. At absolute 0x1180 are 64 brightness and 32 colour-difference unsigned 16-bit quantisers. The first tile begins at or after 0x1240. A tile is bounded by the next offset or the picture end. A maximum of 1024 tiles and 128 Mi samples is accepted; no allocation precedes geometry and tile bounds validation. This increment requires widths divisible by 16 and heights divisible by 8, including each tile; the final tile row may be shorter.

Each 16x8 macroblock contains two 8x8 brightness blocks, then two 8x4 colour difference blocks, followed by eight uninterpreted bits. Entropy is MSB-first with the published DC and AC prefix tables. DC predictors reset per tile, sharing one across the two brightness blocks and using one each for the differences. DC symbol zero means no change; otherwise sign plus magnitude suffix encodes a signed differential. AC uses zero run plus signed magnitude (JPEG extension), EOB and 16-zero run. Scan indices cannot exceed the block. The brightness quantiser multiplier is (scale+4)*2048; colour multiplier is max(4, floor((scale+6)/2))*2048. DC floors replace smaller DC quantisers. Dequantisation rounds fixed-point 16.16 by adding 32768 and arithmetic-shifting 16.

Inverse transform uses separable cosine matrices (orthonormal 8x8 and 8x4 with the braw-pack extra sqrt(2) scale), rounded to nearest sample and biased by 2048. Red uses the second difference at even/even sites, blue the first at odd/odd sites; green sites retain brightness. Clip to 0..4095. This mathematical transform is not claimed bit-identical to either integer or floating-point oracle; verify rounding and scaling independently on real samples before release.

## Observable behaviour

- Given a video stream with braw, brxq, brst, brvn, brs2 or brxh, when queried, the decoder is selected. Other tags or audio are not accepted.
- Given a complete synthetic version 1 or 2 packet with zero coefficients, when decoded, every CFA sample is 2048 and the declared dimensions are returned.
- Given distinct tile predictors or subsequent independent packets, when decoded, no previous tile or packet affects the next.
- Given truncated headers, overlapping offsets, invalid dimensions, out-of-range coefficients or truncated entropy, when decoded, refuse with InvalidDataException; unsupported metadata layout, version or unaligned geometry is refused by name with NotSupportedException. Empty packets yield no picture.
- Given an encoder lookup, no BRAW encoder is selected.

## Verification outstanding

Constructed vectors cover only the layout and numerical cases described here, not interoperability. Download camera originals across bitrate/quality settings; compare 12-bit sensor output against the LGPL proposal and librempeg with explicit layout and rounding conversion; compare developed RGB against SDK ExtractFrame after implementing vendor colour development. Verify all tags, camera generations, metadata, odd dimensions and viewer integration on real footage. Do not remove the missing-format tracking row until these gaps are addressed.

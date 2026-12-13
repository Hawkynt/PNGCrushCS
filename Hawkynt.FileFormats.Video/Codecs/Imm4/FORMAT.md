# Infinity IMM4

Derived from [FFmpeg imm4.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/imm4.c), copyright 2018 Paul B Mahol, LGPL-2.1-or-later (sourcing rung 1). No normative vendor specification is known.

An AVI stream identifies the codec by IMM4. Each packet reverses the bytes within every 32-bit word before MSB-first bit reading; a final partial word is zero-padded as in the reference. The 32-byte header has type at byte 24 (little endian: 0x19781977 intra, 0x12250926 predicted), followed by a little-endian word with quantizer high and low halves. In the original packet, byte 8 below 2 selects fixed geometry from byte 10: 1=352x240, 2=704x240, 4=480x704, 17=352x288, 18=704x288, otherwise 704x576. Other values use the container dimensions.

Macroblocks cover 16x16 Y and two 8x8 chroma blocks in raster order; the six blocks are Y top-left, top-right, bottom-left, bottom-right, Cb, Cr. Intra macroblocks read the chroma pattern VLC, a flag bit, then the luma pattern VLC. Predicted macroblocks begin with a skip bit; otherwise the block-type VLC supplies chroma pattern and intra mode. Mode 3 reads a flag and uses the direct luma pattern; other modes complement it. Mode zero reads two more bits (first is the flag) and adds residuals to the co-located key-picture blocks. Other modes replace blocks with intra samples. **Prediction is from the last intra picture, not the last predicted picture; no displacement vectors are decoded by the reference.** No motion-vector syntax is established.

Intra blocks always read eight DC bits (255 maps to 128), multiplied by eight. Coded AC (or all coefficients for inter blocks) use the reference run/level VLC, including escape with last bit, six run bits and signed eight-bit level. Coefficients are in raster order, not zigzag. For high half zero, quantizer factors are 24/18/12 intra and 30/20/15 predicted, indexed by low half 0–2. Otherwise factor=2*low, offset=low adjusted to odd by subtracting one if even. A high half of 2 and the macroblock flag double selected luma coefficients at indices 1, 8, 16 and (inter only) 0. Dequantized coefficients use signed 16-bit arithmetic. Apply 8x8 IDCT and clip reconstructed samples to 0–255. Return full-range 8-bit YUV420P, cropped to displayed geometry, with ceiling chroma dimensions. The managed decoder limits each dimension to 8192 for bounded allocation.

## Observable behavior

- Given a valid intra packet, when decoded, then its six reconstructed blocks form the expected picture.
- Given a key picture and predicted packets, when decoded, then every predicted packet refers to the same key picture until a new key picture arrives.
- Given a packet with odd geometry, when decoded, then the coded fringe is cropped without losing the last chroma sample.
- Given an unknown frame type, invalid quantizer, impossible geometry, missing reference or truncated VLC, when decoded, then it is refused rather than reading outside the packet.
- Given an empty packet after a picture, when decoded, then it repeats that picture.

The writer is optional in issue #1444: no external encoder exists. This change targets the reader first. Reference corpus: https://samples.ffmpeg.org/V-codecs/IMM4/ (york-water-flag-pole.avi and 200707170736151.avi). Frame-exact comparison remains required; no measurements are claimed without execution.

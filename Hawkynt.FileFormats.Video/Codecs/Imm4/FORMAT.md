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

## FFmpeg-compatible packet authoring

Use an AVI `vids` stream with handler and compression tag `IMM4`. Emit a key packet first and after any coded geometry change. For container-defined dimensions use byte 8 value 2 and zero byte 10. For fixed presets set byte 8 to 0 or 1 and byte 10 to the geometry selector above. Write the two LE u32 values at offsets 24 and 28. Zero the other header bytes in fresh files. Preserve them in native copies. Append the bitstream in MSB-first order within logical words, zero-pad to a complete 32-bit word, and store each word little-endian.

For each macroblock, set the coded mask bit `5-i` for block i if it has AC in an intra block or any coded coefficient in a residual block. The low two bits are the chroma pattern. The high four bits are the luma pattern. Use this code order:

| Macroblock | Prefix before block data |
| --- | --- |
| Key picture | Chroma VLC, flag, luma VLC with direct mask |
| Predicted skip | One bit set to 1 |
| Predicted mode 0 | 0, mode VLC, luma VLC with complemented mask, flag, reserved zero bit |
| Predicted mode 3 | 0, mode VLC, flag, luma VLC with direct mask |
| Predicted modes 1, 2 and 4 | 0, mode VLC, luma VLC with complemented mask |

The mode VLC input is `(chroma << 4) | mode`. Use the constants in `Imm4Vlc.cs`, including the sparse set of chroma/mode combinations. Every chroma mask is available in mode 0 or 3. Mode 1 has chroma masks 0, 1 and 2. Mode 2 has all four. Mode 4 has masks 0, 1 and 3. Choose the shortest code for a symbol when duplicates exist. The chroma codes for 0–3 are `1, 001, 010, 011`. The luma codes for 0–15 are `0011, 00101, 00100, 1001, 00011, 0111, 000010, 1011, 00010, 000011, 0101, 1010, 0100, 1000, 0110, 11`.

For intra, emit an unscaled byte per block for DC, followed by AC tokens if the mask is set. Use canonical DC bytes 0–254. The byte 255 is an alias for 128. For a residual, emit only the marked blocks and start coefficient indexing at zero. Scan raster positions in increasing order and encode the number of skipped coefficients, a signed quantized level and the last flag. The normal symbol is `last*0x4000 + run*128 + abs(level)` followed by a sign bit, 1 for negative. For tuples outside that table or a shorter representation, emit `0000011`, last bit, six-bit run and signed eight-bit level. Stop on the last nonzero level and leave the tail implicit. A quantization candidate reconstructs a coefficient as `factor*level + sign*offset`, with negative sign only for negative levels. Apply the selected luma doubling afterwards. Fit each block using the decoder's signed coefficient range, IDCT rounding and output clipping. Edge blocks can extend the nearest available sample. Store the reconstructed key reference if using residuals.

The tested choices are intra, predicted skip, residual and replacement modes, high halves 0 and 2, the base low halves 0–2, positive custom lows 4 and 5, and fixed and container-signalled geometry. Retain the AVI timing, tags and native packet header data on remux. No additional codec-level user metadata field has been identified.

## Independent fixtures

FFmpeg n9.1 independently decoded fresh AVI fixtures. The 32 × 32 fixture begins with four identical macroblocks, each with DC bytes `40,60,80,100,120,140` and no AC. Use high/low zero, flags zero and byte 8 value 2. The next picture uses quantizer high 2, low 4. Its first macroblock is mode 0, mask `0x20`, flag one, single residual token `01110` in the first luma block. Each of the remaining blocks uses a distinct mode from 1, 2 and 3 with mask zero and replacement DC bytes `10,255,90,110,15,222`. Set the mode-3 flag to one. The last picture uses high zero, low 2, mode 4 for that replacement in the first macroblock and skips the other three. This verifies addition to and copying from the original key picture. The decoded YUV420P SHA-256 is `7b25bd2eab1aca8f208ef740644ff7252d788ae8ee5c1b79b0722886cc46252c`.

A separate 16 × 16 key packet is `00000000000000000200000000000000000000000000000077197819050002008601c9c40d1c07fe0292919100000000`. It codes one normal AC level and two escapes in raster order at positions 1, 8 and 16. With high 2, low 5 and flag one the reconstructed values are +30, −50 and +70. Luma starts at `108 107 106 104 102 100 98 98` in decimal. The decoded YUV420P SHA-256 is `f78619c1ff544daade1ff1ca61bdc8a06d72adb48e8fa4912e027894ad55939d`. Fixed-geometry key/skip pairs covered selectors 1, 2, 4, 17, 18 and 0, plus container-defined 19 × 17. For a single undoubled mode-0 DC residual of level +1 over luma 40, low halves 0, 1 and 2 with high zero produced luma 44, 42 and 42.

Use `ffmpeg -v error -i input.avi -an -fps_mode passthrough -pix_fmt yuv420p -f rawvideo output.yuv` for these checks.

## Archived Windows decoder

The archived x86 `vcmimm4.dll` identifies itself as IMM4Decoder, with ICINFO flags `0xA8`, driver version zero and ICM version `0x0104`. Its SHA-256 is `dba32cdc375545b2116b002dbc0455f2a23b4ff0f78f6e39074f471b91d60848`. In isolated Wine, the compression open returned a handle and compression query, format and maximum-size messages each returned `-1`. Ghidra inspection at DriverProc RVA `0x19D0` confirms the absence of a compression path in this build. REA reported incomplete cleanup, so the static observations were checked through headless Ghidra.

The vendor decode dispatch admits values 0 and 1 at packet byte 8. Its preset 4 passes 704 × 480 to the decode core, and smaller coded heights go through a separate conversion path. The DLL requests 16-bit BI_RGB output. Those observations define a distinct native compatibility target. Byte 8 value 2 and the FFmpeg preset-4 geometry are specific to the FFmpeg-compatible profile here. Native pixel equivalence, the packet prefix semantics and recorder-specific options remain open. [Archived Windows decoder](https://samples.ffmpeg.org/drivers32/newcodecpack/vcmimm4.dll).

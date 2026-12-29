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

The vendor decode dispatch admits values 0 and 1 at packet byte 8. Use one of the tested coded/display pairs below. The native preset 4 uses 704 × 480. The archived driver returns a positive-height 16-bit BI_RGB DIB, with 704 pixels and 1408 bytes per row in these fixtures. It writes the first four stored rows as zero. For 352-wide coded pictures it doubles each horizontal output sample. Short coded heights are expanded into the two output fields. For full-height pictures the driver converts two source regions into alternating output rows. These display conversions are part of the Windows driver path. FFmpeg returns the coded planar geometry and applies its own preset-4 mapping. [Archived Windows decoder](https://samples.ffmpeg.org/drivers32/newcodecpack/vcmimm4.dll).

### Verified native geometry

Use a 40-byte AVI input bitmap header with one plane, source bit count 24 and IMM4 compression. Set the input bitmap's width and height to the display dimensions. Write a key packet with quantizer high and low zero, no coded AC, flags zero and DC bytes `80,110,160,190,128,128` in every macroblock. Follow it with a predicted skip-only packet at the same coded dimensions. Both header byte 8 values produced identical output in the two packets for every selector shown here. Each hash covers one complete bottom-up little-endian BI_RGB picture.

| Byte 10 | Coded geometry | Bitmap geometry | Native raster SHA-256 |
| ---: | --- | --- | --- |
| 1 | 352 × 240 | 704 × 480 | `c16083608abb69891362750f8dc6ea308cc9d859c09b560c1a6b9a725e1a834c` |
| 2 | 704 × 240 | 704 × 480 | `3001d95953ee21b0e5b5cfd98c265912b420f6218caf76702b2908dfdadb5015` |
| 4 | 704 × 480 | 704 × 480 | `130428e470f2865a2e0d7a5e3fa1afb5148415b9d15657f4d67bbd8255a4a80c` |
| 17 | 352 × 288 | 704 × 576 | `15dcfa826b748ff1686c7b7502810475e468eb231585f6f573319e9b80ca4999` |
| 18 | 704 × 288 | 704 × 576 | `ac7e81f7a8ec9337580fd4eaa71b2bc56616f5342513ed7145b382449b7dcd6e` |
| 0 | 704 × 576 | 704 × 576 | `d897920df99503ac62cad195fc88872ea7f7d1290c40723286fc13e377e3651f` |

### Verified native prediction

Use byte 8 zero, selector 1 and the bitmap geometry above. Fill all key-picture macroblocks with DC bytes `110,110,110,110,128,128` at high/low zero, flags zero and no AC. In the predicted packet change only macroblock 36, zero-based in the coded macroblock raster. For residual mode 0 use mask `0x20`, flag one and a single last coefficient with run zero and level +7. For modes 1–4 use mask zero and replacement DC bytes `40,65,215,230,128,128`. Use flag one in mode 3. Follow with an all-skip packet at high/low zero.

All predicted variants produced visible changes and the last skip picture matched the key picture byte for byte. Modes 1–4 produced equal output for a given quantizer in this fixture. The second picture's BI_RGB SHA-256 values are:

| Quantizer high, low | Mode 0 residual | Modes 1–4 replacement |
| --- | --- | --- |
| 0, 0 | `883731016b46af0c7a8d1e181d714358a654cdd8b2bde15983d53b2bfee704b4` | `dbc50660924f4bfdd5d9903f5baa2e0821075ee26ebf76860ee741290f2664ae` |
| 1, 8 | `fdeba8c5a4c8da2ff3319e385ff1d15f11ee0fdd13ca75a21d047739d5747ea2` | `df82c642d373c0fdbb25b2d774767359986fcc9e4416bf786267ddd6118301be` |
| 2, 5 | `4f840a21093a1cb0ae4abcaa35c8f17d402d1960a3a9c46fce3d43467d715244` | `82cb8acf8631cfe515fde593c6a83b1309363e0b7ede69e44dee9cb479a1edfe` |

Capture with `ICM_DECOMPRESS_GET_FORMAT`, `ICM_DECOMPRESS_BEGIN`, and one `ICM_DECOMPRESS` per frame. Mark predicted packets with `ICDECOMPRESS_NOTKEYFRAME`. The output conversion can change pixels elsewhere along a modified row. Compare the full native raster against the fixture hash and the coded YUV separately against the software reference. The packet prefix semantics, recorder-specific metadata and native behavior beyond these tested quantizers and packet classes remain open.

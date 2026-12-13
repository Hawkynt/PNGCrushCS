# Mirillis FIC (FICV)

Derived from [FFmpeg fic.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/fic.c), LGPL-2.1-or-later, Konstantin Shishkov and Derek Buitenhuis (2014). This is a reference-derived specification, not a vendor standard. AVI carries FICV; Matroska can carry the AVI format through V_MS/VFW/FOURCC.

## Packet layout

The 27-byte header starts with 00 00 01 46 49 43 56. Byte 13 is the slice count, byte 17 nonzero repeats the previous displayed picture, byte 23 selects the high-quality matrix if nonzero (otherwise low-quality). Bytes 24–26 are the big-endian cursor section length. After that section is a table of big-endian 32-bit slice offsets relative to the end of the table. The final slice ends at packet end. Width and height are padded to multiples of 16. Nonfinal slice heights are floor(aligned height / slice count / 16) * 16; the final slice takes the remaining rows.

Each slice contains Y, U, V in order, each plane in raster order of 8x8 blocks, MSB first. A one bit skips a block, retaining the previous clean reconstruction. A zero bit is followed by a seven-bit coefficient count (0–64), then signed Exp-Golomb coefficients in JPEG zigzag order, each in [-2048,2048]. Multiply by the selected FIC quantization matrix, narrow to signed 16 bits, and apply FIC's two-pass integer inverse transform (column shift 13, row shift 20, DC rounding bias as in the reference). Clip output to 0–255. Crop padding and return tightly packed YUV420P8.

A 32x32 BGRA cursor, when present, begins at absolute byte 59, with little-endian x/y at 33/35 and width/height at 37/39. Convert to the reference's integer YUVA values, average 2x2 chroma and alpha, blend with denominator 256; preserve the reference's one-sample chroma x offset and paired-row clipping. The cursor is composited on a separate displayed image, not the prediction canvas. Invalid or absent cursor sections are ignored if the packet framing is intact. A decoder option suppresses cursor compositing. A repeat packet retains the displayed image.

## Observable behaviour

- Given a single slice of six zero-coefficient blocks at 16x16, decoding yields 384 samples of value 128.
- Given a decoded picture and a skipped block or repeat packet, decoding retains the corresponding previous samples; a repeat before a reference is rejected.
- Given a valid cursor on a coded picture, the displayed image changes but the clean prediction does not; suppressing the cursor leaves the clean image.
- Given invalid slice lengths, missing reference, excessive coefficient counts or truncated bit fields, decoding rejects the packet without modifying the previous picture.
- Given non-block-aligned dimensions, decoding crops the padded reconstruction.
- Given AVI FICV, registry selection chooses this decoder.

## Limits and validation

The issue explicitly makes writing optional: no independent encoder is available. This change targets decoding only; do not claim writing support. The FATE sample fic/fic-partial-2MB.avi and samples.ffmpeg.org/V-codecs/ficv.avi need frame-by-frame comparison with FFmpeg (including -skip_cursor 1); synthetic packets are not evidence of full interoperability. Unrecognised signatures and invalid slice geometry are rejected rather than concealed.

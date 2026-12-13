# Miro/Pinnacle VideoXL bitstream

Sources: [FFmpeg xl.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/xl.c) (Konstantin Shishkov, LGPL-2.1-or-later, blob 6d60611ad3d9e72107b72069404187598bb1d448); [Video XL](https://wiki.multimedia.cx/index.php/Video_XL) (Mike Melanson's format description). No vendor specification was located. FFmpeg is the decoding oracle.

## Contract

- AVI FourCC VIXL or PIXL, case-insensitive; FFmpeg decoder name xl (not an AVI FourCC). A frame is independently coded, with positive width divisible by four and positive height.
- Each top-to-bottom row contains width bytes. Four-pixel groups occur in reverse horizontal order. Read each group as a little-endian 32-bit word and exchange its 16-bit halves.
- Bits 0–4, 5–9, 10–14, 16–20, 21–25 and 26–30 encode Y0, Y1, Y2, Y3, U and V respectively. Bits 15 and 31 are ignored.
- At the first display group of every row, Y0, U and V are absolute seven-bit seeds (index times four). Other fields are increments modulo 128, relative to the preceding sample of their plane (Y1–Y3 always differential).
- Delta table: 0,1,2,3,4,5,6,7,8,9,12,15,20,25,34,46,64,82,94,103,108,113,116,119,120,121,122,123,124,125,126,127.
- Output is planar YUV 4:1:1, Y then U then V, all rows full height. Multiply reconstructed seven-bit samples by two; no clipping or bit replication. A short packet is invalid; trailing bytes are ignored, including the reported eight extra PIXL bytes.
- Writer uses canonical VIXL, zero reserved bits, nearest seed/delta by absolute error in the reconstructed eight-bit domain (ties choose lowest index), updating prediction from reconstructed values. Each packet is a key frame; no inter-frame prediction. Inputs use the shared YUV411 conversion. For native eight-bit 4:1:1, the absolute sample error is at most 35 (the largest circular gap is 36; an endpoint may fall within that gap; exhaustive enumeration over 128 predictors and 256 targets gives 35); seed error is at most 7. Color conversion and chroma subsampling can introduce additional loss for other input layouts.
- Empty packets are not coded frames and are rejected by the codec; container repeat handling is separate.

## Observable behaviour

Given two distinct rows with two groups each, when decoding, then the reversed group ordering, word exchange, independent row seeds, modulo wrap and U/V plane order are preserved. Given a short packet or a width not divisible by four, when decoding, then it is rejected. Given a native planar picture, when encoding and decoding, then the packet size is width times height, every packet is independently decodable, and the sample error is bounded as above. Given an AVI produced by the writer, when FFmpeg decodes it as yuv411p, then its samples match the managed decoder exactly.

Sample corpus: [pig-vixl.avi](https://fate-suite.ffmpeg.org/vixl/pig-vixl.avi), mirrored at https://samples.ffmpeg.org/V-codecs/VIXL/. Real-file and PIXL hardware interoperability remain to be measured.

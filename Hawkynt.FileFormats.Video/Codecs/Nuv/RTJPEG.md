# NuppelVideo RTJPEG

Authoritative implementation contract for issue #1474. Rung 1: FFmpeg's LGPL-2.1-or-later [nuv decoder](https://ffmpeg.org/doxygen/trunk/libavcodec_2nuv_8c_source.html), [RTJPEG decoder](https://ffmpeg.org/doxygen/trunk/rtjpeg_8c_source.html) and [demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/nuv.c), copyright 2006 Reimar Doeffinger. No separate normative RTJPEG specification was located.

## Packet contract

- A packet includes the 12-byte NUV record header: type, compression, keyframe distance, filter, LE32 millisecond timestamp, LE32 payload size (low 24 bits). Video records start with V; DR records carry 128 LE32 quantization factors, luma followed by chroma, in raster order. Initial tables can also be supplied as codec private data.
- V0 is tightly packed Y, U, V; V1 is RTJPEG; V2 and V3 are LZO1X-wrapped V1 and V0 respectively. VN resets to black (Y=0, chroma=128); VL repeats the preceding image. Geometry is rounded up to even dimensions, and RTJPEG only codes complete 16x16 macroblocks. Edge pixels outside the coded region retain their previous value or the initial black value.
- Each macroblock contains four Y blocks in raster order, then U and V. Each 8x8 block begins with unsigned DC (255 means retain the block), then six bits for the highest AC scan index. AC coefficients descend from that index to 1 in transposed JPEG zigzag order. Signed two-bit values precede escape -2; align to four bits, read signed four-bit values until escape -8; align to eight bits, then read signed bytes. Align after the last coefficient. Multiply by raster quantization factors with signed 16-bit truncation and apply an inverse DCT without a level shift. Clamp samples to 0..255.
- RJPG identifies a secondary header within the decompressed payload: either V at offset 0 or LE16 12 at offset 4; width and height at offsets 6 and 8, quality at offset 10. Derive JPEG standard quantizers as (table * 128) / max(quality,1). A size change resets the reference image.
- Invalid/truncated packet headers, payloads, entropy fields and LZO streams are refused. Decoded images are independent snapshots. Keyframes reset the reference.
- Encoding uses independent frames, full DCT coefficients and fixed tables when dimensions are multiples of 16; otherwise write raw or LZO-raw, preserving edges. Choose a smaller LZO or raw representation when useful. Native YUV420P8 input avoids RGB conversion; other supported layouts are converted through existing YUV helpers. No claim of bit-exact FFmpeg integer IDCT until measured.

## Observable behaviour

Given a 16x16 frame and explicit quantizers of 8, when six DC-only blocks are decoded, then their respective 8x8 regions contain the stated DC byte. Given a predicted frame of six skipped blocks, when decoded after that frame, then it repeats the previous samples. Given a DR update, when the next block is decoded, then the new quantizers apply without emitting a picture for DR. Given raw or LZO-wrapped data, when decoded, then all native samples match. Given a secondary header with changed geometry, when decoded, then output dimensions and state change. Given a truncated block, when decoded, then an invalid-data error occurs.

## Container

The 72-byte file header begins with NuppelVideo or MythTVVideo including NUL, dimensions at 20/24, IEEE double aspect and frame rate at 40/48, packet counts at 56/60/64. Records follow immediately. DR establishes initial quantizers and later updates are forwarded. A 512-byte MythTV X record declares video FourCC at offset 4 of its payload. R seek markers have no payload. The writer emits a video-only NuppelVideo stream with DR before video, using millisecond timestamps. Audio/text writing and non-RTJPEG MythTV video are outside this codec's scope. Oracle: FFmpeg native yuv420p; samples at https://samples.ffmpeg.org/nuv/ and https://fate-suite.ffmpeg.org/nuv/.

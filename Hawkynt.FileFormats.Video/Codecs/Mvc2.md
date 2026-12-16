# Silicon Graphics Motion Video Compressor 2 (mvc2)

Derived from [FFmpeg mvcdec.c](https://ffmpeg.org/doxygen/trunk/mvcdec_8c_source.html), copyright 2012 Peter Ross, LGPL-2.1-or-later (sourcing rung 1), and [FATE](https://fate-suite.ffmpeg.org/mv/12345.mv). No standalone bitstream specification was located.

## Packet grammar

Each packet is intra-only. The first six bytes are big-endian unsigned 16-bit width and height, a bitmap feature byte (must be zero), and an unsigned palette count. Then follow count RGB triples; indices are seven bits, so only the first 128 entries are addressable. FFmpeg initializes missing entries to zero (transparent black). Dimensions are rounded DOWN to multiples of four for decoding, as in FFmpeg; sizes below four or mismatching rounded packet/stream sizes are refused. Encoding requires multiples of four and dimensions representable in the header. Each block describes 4x4 pixels, in raster order; the last nine bytes of codec private data equal to ASCII BottomUp followed by a NUL indicate vertically reversed output.

* First byte 11xxxxxx: solid grey, expand six bits as (v << 2) | (v >> 4).
* First byte 10xxxxxx: solid colour, six-bit blue expanded as above, followed by full green and red bytes.
* First byte 0iiiiiii, second 1jjjjjjj: equal indices mean solid palette colour; different indices are followed by a little-endian 16-bit mask, selecting the second colour for set bits. Bit 0 is the first pixel.
* First and second bytes have bit 7 clear: six further palette indices (low seven bits), then the same little-endian mask. Each consecutive pair belongs to one 2x2 quadrant, in raster order.

There is no repeat/run opcode in the available reference; adjacent equal blocks are independently coded, including across rows. The unknown nonzero bitmap feature is refused by name, not guessed. Truncated blocks are rejected, rather than producing uninitialized pixels; trailing bytes after a complete frame are ignored. Empty packets yield no picture. Output is BGRA32, alpha 255 except for missing palette entries, matching FFmpeg on little-endian machines.

## Writing

The writer chooses a frame palette of up to 128 colours (all distinct source colours if they fit, otherwise a regular 125-entry RGB cube), represents each quadrant with two colours and one mask, and uses shorter solid or two-colour forms where applicable. Lossy: alpha is discarded and colours may be approximated; any RGB channel error is at most 255, while representable solid and two-colour quadrant patterns with a fitting palette are exact. No previous-frame state is used. Each packet is a key frame and passes through its timestamp.

## Observable behaviour

Given a packet of each of the four block forms, when decoded, then the expected BGRA pixels appear at the specified positions. Given identical blocks crossing a row boundary, each is independently placed. Given a nonaligned input geometry, the reader crops down as above, while the writer refuses it by name. Given a truncated packet or a nonzero bitmap feature, decoding fails predictably. Given a representable image and a fresh decoder, encoding and decoding reproduces its colour exactly. Given an empty packet, no frame is emitted and the next key frame decodes independently. Given a high-colour image, encoding remains bounded and deterministic.

Native SGI Movie demux/mux is tracked separately in #1489. FFmpeg does not advertise mvc2 in its AVI or MOV codec tag tables; do not claim such interoperability without testing.

# MTS2 (Microsoft Expression Encoder Screen)

Sources: [FFmpeg mss4.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/mss4.c), [mss34dsp.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/mss34dsp.c) (LGPL-2.1-or-later), [MultimediaWiki](https://wiki.multimedia.cx/index.php/Expression_Encoder_Screen_Capture_Codec). Sourcing rung 1.

Each packet begins with big-endian 16-bit width and height, two bytes ignored by FFmpeg (the wiki identifies the first as 2 for intra, 3 for inter; the second is zero), quality (1–100), and frame type (0 intra, 1 inter, 2 repeat). Remaining bits are MSB first. The packet height must match the stream; its width is positive and may be smaller than the stream width. Decode only the stated raster of macroblocks into the stream-sized canvas, cropping at the display boundary. Uncoded columns retain their preceding samples, or are zero-initialized if no preceding picture exists. The raster uses 16x16 macroblocks: prefix 0 skips (inter only), 10 selects DCT and 11 selects vector image. Repeat packets have no block data. An empty container packet repeats an existing reference.

Vector image mode: three independent 1–4 entry vectors; unary lengths map to [4,2,3,1] for luma and [4,1,2,3] for chroma. Canonical Huffman-coded signed differences update each entry modulo 256 against its previous value in this frame. Per-row selectors reuse the above row, change at a split, or change per pixel; alternatively two constant-selector spans are coded component-first. A selector outside the vector reads a cached or explicit sample (8 bits at quality 100, otherwise 6 bits shifted left two). Vector and literal caches reset as in the reference decoder.

DCT mode: four luma and two chroma 8x8 blocks, JPEG AC Huffman tables and zigzag ordering, codec-specific DC Huffman categories, spatial DC prediction, JPEG quantisation matrices scaled by quality, and the reference integer inverse transform. Chroma is expanded by 2x2 replication. Non-DCT blocks reset their DC predictors.

Output is native 8-bit YUV444, with BT.601 limited-range display conversion provided by the existing pixel converter. Writer uses the quality-100 vector subset, which can represent every native sample exactly, plus skip and repeat frames. RGB input is converted to YUV; it is not RGB-bit-exact. DCT writing is not required for this lossless subset.

## Observable behaviour

- Given a valid vector intra packet, when decoded, then its planes equal the stated samples.
- Given a DCT packet, when decoded, then integer reconstruction matches the reference decoder.
- Given a reference followed by a repeat or skipped block, when decoded, then the prior samples remain unchanged.
- Given a packet whose coded width is smaller than the stream width, when decoded, then only its macroblock columns are updated; an uncoded right-hand region retains its previous samples.
- Given split, above-row, per-pixel and literal-cache vector commands, when decoded, then all samples follow their specified selectors.
- Given identical DCT coefficients at different qualities, when decoded, then quantisation changes the reconstructed values.
- Given arbitrary native YUV444 input including odd dimensions, when written and read, then every visible sample is unchanged.
- Given an invalid header, truncated code, or inter frame before a reference, when decoded, then InvalidDataException is raised without replacing the last good reference.
- Given an AVI or ASF carrying MTS2, when demuxed, then the registry selects this codec by FourCC.

Independent conformance target: FFmpeg mts2, native yuv444p. Constructed packets do not substitute for the real XESC corpus.

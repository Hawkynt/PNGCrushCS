# MidiVid VQ (MVDV)

Implementation contract for #1458. Sources: [FFmpeg midivid.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/midivid.c) (copyright 2019 Paul B Mahol, LGPL-2.1-or-later, sourcing rung 1), [MultimediaWiki](https://wiki.multimedia.cx/index.php/Midivid) and [sample directory](https://samples.ffmpeg.org/V-codecs/MVDV/). Where the wiki's compression flag description contradicts FFmpeg, follow FFmpeg.

## Wire syntax

- AVI FourCC MVDV, case insensitive; 8-bit planar YUV 4:4:4 output. Width and height must be positive multiples of four; implementation allocation limit is 32 Mi pixels.
- Packet: two advisory LE32 words (not interpreted by FFmpeg), then LE32 compression flag: zero = LZSS, nonzero = raw. Payload begins with LE16 vector count and LE16 intra flag (nonzero = intra).
- Inter payload adds LE32 count of updated 2x2 vectors, followed by a bitmap of 4x4 groups, one bit per group, rows padded to a multiple of eight bits. Bits are LSB first; one updates all four vectors, zero retains the previous frame. Map and vector traversal start at the bottom of the picture.
- Codebook contains 12 bytes per vector: Y,U,V triples for bottom-left, bottom-right, top-left, top-right. Maximum addressable count is 512.
- If count exceeds 256, a packed LSB-first high-index-bit stream precedes low index bytes. Intra high-bit length is floor(block count/8) in FFmpeg; inter length rounds up. An intra picture with a partial high-bit byte has an implicit zero high byte for that tail. Updated vectors consume indices in bottom-up raster order; skipped ones consume none.
- LZSS operates on the entire payload. Each LE16 flag word describes sixteen tokens, LSB first; zero is a literal byte, one is a two-byte match (12-bit backward distance, low nibble plus three length). Overlap is permitted. Distance zero reserves zero bytes in this implementation. A final short group may be padded by FFmpeg's byte reader with zero literals; missing bytes needed for the picture are refused here. Trailing payload padding is ignored.
- No separate Huffman mode is defined for MVDV by either source; Huffman is documented for other MidiVid FourCCs (notably MVHA). Do not conflate them.

## Observable behaviour

- Given a raw or LZSS packet with a valid codebook, when decoded, then planar samples match the specified bottom-up vector positions exactly.
- Given a delta packet with zero update bits or an empty AVI repeat packet following a valid frame, then the previous samples are returned unchanged; output buffers do not alias decoder state.
- Given a key packet after an earlier picture, then its samples are independent of prior state.
- Given an invalid geometry, out-of-range index, truncated required field or impossible LZSS distance, then refuse without changing the last good picture.
- Given native YUV444 input, the encoder writes an intra or inter packet with a deterministic codebook of at most 256 vectors. Exact for up to 256 distinct vectors; above that, select nearest squared-error vector from the retained dictionary. Per-sample error cannot exceed 255 (no tighter universal bound claimed). Other supported input layouts are converted through the shared converter. The first picture and every thirtieth picture are independent key frames. Other pictures may omit 4x4 groups whose reconstructed vectors equal the reference; the writer chooses the smaller raw or LZSS payload, and only chooses a delta when smaller than the corresponding intra packet. FFmpeg has no encoder; its decoder is the interoperability oracle.
- Given a non-multiple-of-four picture, refuse rather than pad or crop implicitly.

## Validation

Construct raw, compressed, inter, nine-bit and malformed vectors; compare generated AVI output with FFmpeg in native yuv444p. Real corpus: bbglogo.avi and midway.avi; external measurements must be recorded only after execution.

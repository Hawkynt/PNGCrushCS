# Bitmap Brothers JV video (jv)

Issue #1203. Native JV container work is tracked separately in #1202.

## Packet contract

The canonical stream tag is `JV  ` (matching native JV container #1202); also accept NUL-padded `jv` tags or codec id `jv`. The stream supplies positive dimensions divisible by eight and a depth of eight (zero means unspecified). A packet is a little-endian uint32 video length, a byte compression type, exactly that many coded video bytes (at most 0xFFFFFF) and optionally 768 palette bytes (256 RGB triples of six-bit components). The palette follows the video in the codec packet, not necessarily in a container's own physical layout. Start with black and zero indices; expand each palette component by (v << 2) | (v >> 4). Reject out-of-range palette components, incomplete packets, unsupported nonempty video types and dimensions; limit allocations to 64 Mi pixels. A palette-only packet updates the palette and returns no frame, as FFmpeg does. A completely empty repeat packet returns no frame. A coded repeat block retains the preceding index values, not the preceding RGB values. Returned frames own their indices and RGB palette.

Type 0 and 1 both decode BTC in FFmpeg (the wiki's raw type 0 differs; follow the reference decoder). Type 2 requires exactly one video byte, an index filling the frame. BTC is MSB-first; raster-order 8x8 blocks have two-bit opcodes: 0 retain, 1 fill (8-bit index), 2 two-colour mask (two 8-bit indices followed by one selector bit per pixel), 3 subdivide in top-left, top-right, bottom-left, bottom-right order, or four raster-order literal indices for a 2x2 leaf. For masks, 8x8 rows run 7..0; 4x4 rows run 2,3,0,1; 2x2 rows run 0,1. Columns always run left to right. Padding bits in the last byte are ignored. Invalid packets do not change the retained picture or palette.

## Writer

Write independent type 2 solid or type 0 BTC pictures (fill or recursively split to literal 2x2 leaves), always with a complete palette. FFmpeg and the native JV demuxer mark type 0 and 2 as key frames, but type 1 as predictive; emitting type 0 for fully painted BTC pictures preserves seekability through mux/demux. Original game playback of type 0 BTC is not established by the conflicting wiki description. Input is opaque Indexed8, or RGB24/BGR24 whose colours can be represented exactly with at most 256 six-bit RGB colours; refuse unrepresentable colour values, missing palette, and out-of-range indices rather than silently quantizing. Indexed8 requires RGB palette data. Every packet is independently decodable, with no delay; each is marked key both at the codec boundary and by the native demuxer's type convention. No external runtime dependency.

## Observable behaviour

- Given a solid packet and palette, decoding returns the stated index everywhere and the expanded palette.
- Given a previous picture, skip blocks preserve its indices even when the palette changes.
- Given nested split blocks and masks, decoding places indices in the specified traversal order.
- Given truncated fields or invalid geometry, decoding refuses without changing persistent state.
- Given a representable image, encoding and decoding reproduces its displayed colours exactly; each packet can be decoded in a fresh decoder.

## Evidence

Sourcing rung 1: [FFmpeg jvdec.c](https://ffmpeg.org/doxygen/trunk/libavcodec_2jvdec_8c_source.html), copyright (c) 2011 Peter Ross, LGPL-2.1-or-later; [FFmpeg demux packet contract](https://ffmpeg.org/doxygen/trunk/libavformat_2jvdec_8c_source.html); [MultimediaWiki JV](https://wiki.multimedia.cx/index.php/JV). Writer independently implements the inverse. Corpus: [FATE intro.jv](https://fate-suite.ffmpeg.org/jv/) and [E_INTRO.JV](https://samples.ffmpeg.org/game-formats/jv/). The opt-in corpus checks in JvRealSampleOracleTests compare complete pictures to FFmpeg and compare intro.jv to the seven published [FATE RGB24 frame checksums](https://github.com/FFmpeg/FFmpeg/blob/master/tests/ref/fate/jv). Set JV_SAMPLES to the sample directory. EncoderOracleTests.JvIndependentPicturesDecodeInFFmpeg wraps two encoded packets in a fixture-only native envelope and compares RGB24 output. Neither the corpus checks nor the encoder oracle have yet been executed; no external conformance claim is made.

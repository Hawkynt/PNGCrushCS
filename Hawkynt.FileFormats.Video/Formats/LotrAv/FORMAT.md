# Interplay Lord of the Rings AV

Source: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Interplay_AV) and [Michal Benes's engine, av.c](https://github.com/hypnagonia/lotr/blob/master/av.c) (LGPL-2.1-or-later, sourcing rung 1). The engine's player waits 66 ms per picture; the container has no explicit timing field. This reader models one picture per 732 audio samples at 11025 Hz (approximately 15.06 fps), not the audio prebuffer's physical file order as presentation time.

## Bytes on disk

* 768 bytes of initial VGA RGB palette (256 triples), retained verbatim as video codec private data.
* Fourteen consecutive 732-byte unsigned mono PCM packets at 11025 Hz.
* Each picture begins with 504 two-byte tile descriptors (28 by 18 tiles, 8 by 8 pixels, raster order). Each FF FF descriptor adds exactly 64 indexed pixels after the entire descriptor table, in descriptor order. Other descriptors reference a tile in the current or previous picture. For a descriptor (a,b), the source byte-position expression is a + 256*b; its remainder modulo 224 is x, its quotient divided by two is y, and the quotient's low bit XOR the frame number's low bit selects previous (1) or current (0) picture. Raw tiles are installed before references are resolved. No per-picture size field exists.
* A 732-byte audio packet follows each picture when present; EOF after a complete picture or after its complete following audio packet is accepted (the reference player allows both). Partial tables, raw tile bodies and audio blocks are errors.
* There is no magic, count, index, palette-change chunk or other metadata. Extension-only selection is required; no byte-only signature claim. A flipped palette byte is not a signature test.

## Packet contract

Video stream zero: 224 by 144, 8-bit indexed, codec ID lotr-av (local tag LOTR), private data is the initial palette. Video packet is the descriptor table and its raw tile data, unmodified. All-raw frames are independent; conservatively mark only these as keyframes. Audio stream one: WAVE PCM tag 1, 8 bits, one channel. Timestamps start at zero per stream, in units of one picture or one audio sample respectively; audio advances 732 samples per packet. Initial audio is stored ahead of the pictures and therefore storage order is not globally timestamp sorted.

Muxing copies only native packets in their original order with the original palette and fixed geometry; no arbitrary codec conversion, dynamic palette, additional stream, index or timing override is defined. The simplest fixture is an all-raw picture with fourteen initial PCM packets. No independent writer verification has yet been performed.

## Observable behaviour

Given a constructed palette, fourteen audio blocks, an all-raw picture and a reference picture, when demuxed, then the original palette, exact packet bytes, stream geometry, timestamps and conservative keyframe flags are returned. When remuxed, then the bytes are identical. Given a truncated later packet, complete earlier packets remain available and enumeration reports InvalidDataException. Given arbitrary bytes, the signature probe does not assert AV identity. Given a malformed native packet or incorrect stream order, the muxer rejects it.

Oracle: na_game_tool 0.6.0 (GPL-3.0, https://nihav.org/game_tool.html) with -f lotr-av. No oracle has been executed and no retail corpus has been verified. For the separate picture decoder, the two frame buffers start at zero and rotate on each successful packet. All raw tiles are installed first; reference tiles are then copied in raster order, row by row with overlap-safe copies. The reference player permits a tile to cross a source scanline boundary provided the last source byte is within the frame buffer. Palette components are multiplied by four (the engine's lotr_sdl.c); the standalone decoder applies the complete supplied palette rather than retaining the original game's first nine UI colors. A bit-exact comparison against NihAV remains outstanding. The decoder uses packet frame ordinal parity, including when a new decoder starts at an independently coded frame. The viewer must use extension fallback for this signatureless format and support native save plus conversion to a different supported codec.

The optional `EncoderOracleTests.LotrAvWriterPreservesPicturesAndPcmThroughNihav` runs with `NA_GAME_TOOL` pointing to na_game_tool 0.6.0 and FFmpeg available. It compares all RGB24 output and PCM bytes with a constructed native clip. It has not yet been executed; the external archive was unavailable to the current validation environment.

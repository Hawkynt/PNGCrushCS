# Creature Shock AVS

Specification for [#1219](https://github.com/Hawkynt/PNGCrushCS/issues/1219). Sources: [FFmpeg decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/avs.c), [demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/avs.c), and [MultimediaWiki AVS](https://wiki.multimedia.cx/index.php/AVS). The native container is also tracked separately in #1189.

## Observable behaviour

- Given a stream tagged `avs` (synthetic four-byte tag `avs `), when a packet supplies a palette followed by a video block, then it yields one 318×198 indexed picture with its own immutable RGB palette snapshot. Palette entries use six-bit components expanded by (v << 2) | (v >> 4).
- Given an intra block (subtype 0), when decoded, then all 106×66 vectors of size 3×3 are replaced from a 256-entry row-major vector dictionary. Given a predicted block (subtypes 1, 2, 3), then vectors have sizes 3×3, 2×2, 2×3 respectively; the MSB-first change bitmap is padded separately to whole bytes on each vector row. A set bit consumes an index and replaces the vector; a clear bit copies the previous index pixels. The palette persists independently of the picture. An empty packet repeats the previous picture if one exists.
- Given an independent intra picture with a full palette, when decoding starts there, then it needs no earlier packet. A partial palette requires preceding palette state even on an intra picture.
- Given malformed lengths, truncated dictionary/bitmap/indices, invalid palette ranges or components, or an unknown video subtype, then decoding refuses without changing previous state. No dimensions other than 318×198 or depth other than 8 are supported.
- Given an RGB picture representable with at most 256 six-bit RGB colours and 256 distinct 3×3 vectors, when encoded, then a full palette and intra dictionary reproduce its colour bytes exactly; all encoded pictures are independently decodable. Other pictures are refused by name rather than silently quantized. Alpha is not represented.
- Given the native container signature `77 57 10 00`, then the video container recognizes it, not AVI Synth scripts, Chinese AVS or the unrelated AVS image. All integers are little endian: width, height, depth and integer FPS are 16-bit, followed by a 32-bit frame count. A frame starts with a nonzero 16-bit marker and a 16-bit length including its header; zero marker ends the stream. Each block starts with subtype, type and 16-bit inclusive length. Type 1 is video, 2 VOC audio, 3 palette, 4 game data.
- Given native audio interleaved with video, then it is exposed separately, not fed to the video decoder. VOC blocks may span AVS audio chunks; the documented sound form is mono unsigned 8-bit PCM, rate 1000000/(256-divisor). Game data is not visual content. Full audio muxing, opaque game metadata remux and independent audio verification belong to #1189.
- Given packets from the encoder, when muxed to native AVS, then each becomes a frame with its palette and video blocks, and the header carries the actual count and integer rate. No other container binding is asserted without evidence.

## Evidence

Synthetic vectors test each subtype, row padding, palette-only changes within a packet, truncation, seek, repeat, and round-trip. FFmpeg sample corpus: OUTATIME.AVS, INT0_0.AVS, THEEND.AVS. Independent verification is pending until samples and the encoder output are exercised by FFmpeg. No oracle claim is made before that happens.

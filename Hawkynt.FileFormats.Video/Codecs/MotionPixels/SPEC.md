# Motion Pixels (DOS MVI, MVI1/MVI2 Video for Windows)

## Native DOS packet contract

The native dialect is the one read by FFmpeg's motionpixels decoder. Its two-byte configuration is taken from the codec private data. Byte 1 bit 1 enables a retained rectangle pass before the colour-fill pass; byte 0 equal to 5 selects one 18-bit delta-size field rather than two. Native MVI container support is tracked separately in #1326.

Bits are most significant first inside little-endian 32-bit words; an incomplete final word is not reversed. Each rectangle pass has two 12-bit counts, for 8-bit and 4-bit width-minus-one/height-minus-one respectively. Offsets have floor(log2(width*height))+1 bits; colour fills add a 15-bit RGB555 value. Rectangles are clipped to the frame. Retained run lengths occupy one byte as in the reference implementation; width 256 wraps to zero in the delta walk, although a fill still paints all 256 pixels. Retained rectangles leave previous pixels unchanged. A zero 4-bit delta-code count ends the frame after fills. Otherwise an unmarked origin is seeded with RGB555. A single code has an implicit zero-bit Huffman code; multiple codes specify maximum depth, 4-bit symbols and a right-to-left unary depth traversal. An 18-bit size (plus a second one except for configuration 5) gates delta decoding. Vertical prediction reconstructs the first column, then even rows followed by odd rows; luminance is updated at each unmarked pixel and chroma on the 4-by-4 grid. Deltas are (symbol-7) times the previous gradient scale, doubled after symbols 0 and 14; components clip to Y 0..31, V/U -32..31 (the signed power-of-two clipping range for p=5 in FFmpeg's av_clip_intp2). RGB reconstruction and reverse lookup follow the reference's integer formulas and table generation.

## Video for Windows packet contract

The updated [MultimediaWiki revision 16125](https://wiki.multimedia.cx/index.php?title=Motion_Pixels&oldid=16125) distinguishes native DOS packets from MVI1, MVI2.0, MVI2.1 and MVI2.2. AVI carries MVI1/MVI2 in fccHandler, while biCompression contains a 16-bit flags word followed by ASCII i1/i2. Do not treat this word as native DOS extradata. Both MVI1 and MVI2.0 packets begin with an intra flag, followed by a retained map only on inter pictures, then the fill map and delta count. This subset accepts the five documented colours space identifiers for fill-only pictures, with no optional flags other than bit 13; offsets use ceil(log2(width*height)). Rows are bottom-up unless bit 13 is set, in which case they are top-down. The compression suffix must match the handler. A zero delta-code count ends the fill-only picture. Nonzero delta codes are refused for Video for Windows: its distinct field/line order and optional coding modes require further implementation. The decoder refuses golden-frame, cropping, low-resolution, dynamic/smooth delta, alternative output, trial watermark and single-field flags instead of interpreting them as DOS packets. MVI2.1/2.2 also have a different rectangle map format.

All output expands each five-bit sample by bit replication to RGB24. Empty packets repeat the previous picture. Invalid/truncated packets fail without committing partial state.

## Writer subsets

With native two-byte configuration or the codec ID motionpixels, write independent RGB555-quantized pictures with fill rectangles and zero delta codes. Equal-colour rectangles are coalesced; when more than 4095 large rectangles and 4095 small rectangles would be needed, use an independently coded adaptive-delta picture instead. This native writer is tested through a minimal test-only MVI wrapper. The normal AVI writer emits the corresponding flags-plus-i1/i2 header, an intra bit and fill-only pictures. If the exact quantized fill map overflows, partition the picture into bounded rectangular tiles and choose the midpoint of each tile's five-bit channel ranges. The native and AVI exact-fill forms differ from eight-bit RGB by at most seven units per channel; AVI tiled fills have a worst-case bound of 135, while native adaptive deltas do not have a useful tight per-channel bound. Alpha is discarded. Every encoded frame is independent.

## Observable behaviour

- Given INTRO.MVI or INTRO-partial.MVI, when the test-only container splitter supplies the coded packets, then each reconstructed RGB555 word matches FFmpeg's native decode. The partial FATE file compares only complete packets.
- Given a native fill packet, when decoded, then its rectangle colours are reconstructed exactly in RGB555.
- Given a retained picture or an empty packet, when decoded, then unchanged samples persist.
- Given repeated maximum chroma deltas, when decoded, then signed chroma reaches 31 rather than saturating at 15.
- Given different Huffman trees on successive native frames, when decoded, then each frame uses only its own tree.
- Given a truncated packet, when decoded, then an InvalidDataException is raised and the previous picture remains intact.
- Given a small RGB picture, when encoded and decoded, then each channel differs by at most seven.
- Given a dense large native picture, when encoded, then a legal delta packet is produced rather than overflowing the rectangle count.
- Given an AVI MVI1 or MVI2.0 fill packet with the intra flag and real compression flags, when decoded, then its stored bottom row is displayed at the bottom.
- Given AVI orientation bit 13, when decoded, then stored rows are displayed top-down.
- Given a mismatched AVI handler and compression suffix, when created, then the stream is refused.
- Given an AVI fill-only clip, when opened in the viewer, then it can be stepped and converted to and from a lossless AVI codec.
- Given an unsupported AVI delta or optional coding mode, when decoded, then the specific unsupported dialect is refused.
- Given a dense AVI picture, when encoded, then the bounded tile fallback writes an independently decodable fill map.

## Evidence and limits

Rung 1: [FFmpeg motionpixels.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/motionpixels.c) (Gregory Montoir, 2008) and [motionpixels_tablegen.h](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/motionpixels_tablegen.h) (Reimar Döffinger, 2009), LGPL-2.1-or-later, for native DOS coding. Rung 4: the updated MultimediaWiki documentation and [Kostya's MVI2 reverse-engineering notes](https://codecs.multimedia.cx/2025/08/mvi2-done/) for the AVI fill subset; NihAV is AGPL-3.0 and is not copied or translated. FFmpeg has no RIFF codec mapping for these AVI variants. Native sample-corpus and independent AVI interoperability verification remain required.

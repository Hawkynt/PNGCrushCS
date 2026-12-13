# Motion Pixels (DOS MVI, MVI1/MVI2 Video for Windows)

## Native DOS packet contract

The native dialect is the one read by FFmpeg's motionpixels decoder. Its two-byte configuration is taken from the codec private data. Byte 1 bit 1 enables a retained rectangle pass before the colour-fill pass; byte 0 equal to 5 selects one 18-bit delta-size field rather than two. Native MVI container support is tracked separately in #1326.

Bits are most significant first inside little-endian 32-bit words; an incomplete final word is not reversed. Each rectangle pass has two 12-bit counts, for 8-bit and 4-bit width-minus-one/height-minus-one respectively. Offsets have floor(log2(width*height))+1 bits; colour fills add a 15-bit RGB555 value. Rectangles are clipped to the frame. Retained run lengths occupy one byte as in the reference implementation; width 256 wraps to zero in the delta walk, although a fill still paints all 256 pixels. Retained rectangles leave previous pixels unchanged. A zero 4-bit delta-code count ends the frame after fills. Otherwise an unmarked origin is seeded with RGB555. A single code has an implicit zero-bit Huffman code; multiple codes specify maximum depth, 4-bit symbols and a right-to-left unary depth traversal. An 18-bit size (plus a second one except for configuration 5) gates delta decoding. Vertical prediction reconstructs the first column, then even rows followed by odd rows; luminance is updated at each unmarked pixel and chroma on the 4-by-4 grid. Deltas are (symbol-7) times the previous gradient scale, doubled after symbols 0 and 14; components clip to Y 0..31, V/U -32..31 (the signed power-of-two clipping range for p=5 in FFmpeg's av_clip_intp2). RGB reconstruction and reverse lookup follow the reference's integer formulas and table generation.

## Video for Windows packet contract

The [MultimediaWiki revision 16125](https://wiki.multimedia.cx/index.php/Motion_Pixels) distinguishes DOS from MVI1, MVI2.0, MVI2.1 and MVI2.2. AVI carries MVI1/MVI2 in fccHandler and a 16-bit flags word followed by ASCII i1/i2 in biCompression. Bit 13 selects top-down storage. The low nibble selects RGB or YUV with chroma blocks 2x1, 2x2, 4x2, 4x4. MVI2 extended flags 0x0200 and 0x0080 select the new map format and intra coding parameters. An extended intra header gives a three-bit mode, low-resolution bit, smooth-delta bit, serial bit and cropping bit; this implementation refuses low-resolution, serial and cropping rather than guessing their reconstruction. The mode and smooth selection persist over interframes. Other optional flags (golden frame, single-field, watermark, alternative output) remain refused.

An intra bit precedes the retained map (inter only) and fill map. Classic map counts are 12 bits and offsets have ceil(log2(area)) bits, at least one. Extended maps are independent consecutive 8192-pixel address ranges, each with two 8-bit counts and 13-bit relative offsets. Rectangle width and height are minus-one fields, 8 or 4 bits. Fill values are literal RGB555. Rectangles can be clipped at edges, but a VfW width of 256 is refused (the independent decoder does not accept it).

A nonzero delta count is followed by a 15-bit origin seed if the origin is unmarked, then the code description (same unary Huffman grammar as DOS). Two 18-bit symbol counts (19 bits for area > 76800) split the decoded symbols into field streams. All vertical prediction consumes stream zero; it advances down column zero, with RGB components updated on every unmarked row, or Y on every row and chroma on the last row in each subsampling-height group. A marked pixel supplies the predictor from its RGB555 value. RGB mode independently predicts R/G/B; YUV mode uses the inverse lookup and clamps chroma to -31..31. For classic deltas, an extreme symbol doubles the next delta for that component, and a marked run resets scales. Smooth deltas concatenate an extreme value with twice each following value until a non-extreme symbol, refusing cumulative magnitude >=64.

Horizontal prediction visits rows in natural order for RGB and classic 2x1, reversed pairs for 2x2, 4x2 and smooth 2x1, and reversed groups of four for 4x4. For natural order the even rows consume field one and odd rows field zero. For reversed groups the first visited row consumes field zero, the next field one, alternating; chroma is updated at horizontal block boundaries on the first visited row of each group and reused on the others. A marked region provides its stored chroma at those boundaries. The reconstructed first column is already predicted, not decoded twice. Chroma-grid modes with partial vertical groups are refused for predictive packets pending evidence for the edge permutation; fill-only packets allow odd dimensions. The first field must be consumed exactly; up to two unused symbols at the end of the second field are accepted, as in the independent decoder.

Behavioral evidence for these distinctions is the AGPL-3.0 NihAV mirror [motionpixels.rs](https://github.com/chiririll/nihav/blob/main/nihav-misc/src/codecs/motionpixels.rs) and [render.rs](https://github.com/chiririll/nihav/blob/main/nihav-misc/src/codecs/motionpixels/render.rs), blobs 6e536b3f0732f377d938d3b220079ff095407096 and d2bb5d7a86592851ff8a4b3c482386ebbbfe6cc9. The C# reconstruction is original, using a single parameterized traversal, not a port of its per-mode functions.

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
- Given a classic RGB predictive packet, when decoded, then both field symbol counts are honored and the vertical/horizontal gradients reconstruct the expected RGB555 ramp.
- Given an extended MVI2 intra packet with a chunked map, when followed by an inter packet, then its mode is retained and both maps are interpreted in their 8192-pixel address ranges.
- Given an unsupported AVI optional coding mode, when decoded, then the specific unsupported dialect is refused.
- Given a dense AVI picture, when encoded, then the bounded tile fallback writes an independently decodable fill map.

## Evidence and limits

Rung 1: [FFmpeg motionpixels.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/motionpixels.c) (Gregory Montoir, 2008) and [motionpixels_tablegen.h](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/motionpixels_tablegen.h) (Reimar Döffinger, 2009), LGPL-2.1-or-later, for native DOS coding. Rung 2: behavioral specification from the AGPL-3.0 NihAV mirror; rung 4: the updated MultimediaWiki documentation and [Kostya's MVI2 reverse-engineering notes](https://codecs.multimedia.cx/2025/08/mvi2-done/) for the AVI syntax; NihAV is AGPL-3.0 and is not copied or translated. FFmpeg has no RIFF codec mapping for these AVI variants. Native sample-corpus and independent AVI interoperability verification remain required.

# Motion Pixels (MVI1/MVI2)

## Packet contract

The supported dialect is the one read by FFmpeg's motionpixels decoder. Its two-byte configuration is taken from the codec private data (or the low two bytes of the AVI compression flags when the stream handler is MVI1/MVI2). Byte 1 bit 1 enables a retained rectangle pass before the colour-fill pass; byte 0 equal to 5 selects one 18-bit delta-size field rather than two. AVI tags with explicit private bytes are also accepted. Native MVI container support is tracked separately in #1326.

Bits are most significant first inside little-endian 32-bit words; an incomplete final word is not reversed. Each rectangle pass has two 12-bit counts, for 8-bit and 4-bit width-minus-one/height-minus-one respectively. Offsets have floor(log2(width*height))+1 bits; colour fills add a 15-bit RGB555 value. Rectangles are clipped to the frame. Retained run lengths occupy one byte as in the reference implementation; a width of 256 wraps to zero in the delta walk, although a fill still paints all 256 pixels. Retained rectangles leave previous pixels unchanged. A zero 4-bit delta-code count ends the frame after fills. Otherwise an unmarked origin is seeded with RGB555. A single code has an implicit zero-bit Huffman code; multiple codes specify maximum depth, 4-bit symbols and a right-to-left unary depth traversal. An 18-bit size (plus a second one except for configuration 5) gates delta decoding. Vertical prediction reconstructs the first column, then even rows followed by odd rows; luminance is updated at each unmarked pixel and chroma on the 4-by-4 grid. Deltas are (symbol-7) times the previous gradient scale, doubled after symbols 0 and 14; components clip to Y 0..31, V/U -16..15. RGB reconstruction and reverse lookup follow the reference's integer formulas and table generation. Output expands each five-bit sample by bit replication to RGB24. Empty packets repeat the previous picture. Invalid/truncated packets fail without committing partial state.

## Writer subset

Write independent RGB555-quantized pictures with fill rectangles and zero delta codes. Equal-colour rectangles are coalesced; when more than 4095 large rectangles and 4095 small rectangles would be needed, use an independently coded adaptive-delta picture instead. The writer currently emits independent frames, including identical inputs. The writer emits explicit two-byte configuration and AVI handler tags; no claim of stock AVI recognition is made without an oracle result. The fill form has at most seven units of error per 8-bit RGB channel; the delta fallback is lossy and not subject to that bound. Alpha is discarded.

## Observable behaviour

- Given a fill packet, when decoded, then its rectangle colours are reconstructed exactly in RGB555.
- Given a retained picture or an empty packet, when decoded, then unchanged samples persist.
- Given different Huffman trees on successive frames, when decoded, then each frame uses only its own tree.
- Given a truncated packet, when decoded, then an InvalidDataException is raised and the previous picture remains intact.
- Given a small RGB picture, when encoded and decoded, then each channel differs by at most seven.
- Given a dense large picture, when encoded, then a legal delta packet is produced rather than overflowing the rectangle count.

## Evidence and limits

Rung 1: [FFmpeg motionpixels.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/motionpixels.c) (Gregory Montoir, 2008) and [motionpixels_tablegen.h](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/motionpixels_tablegen.h) (Reimar Döffinger, 2009), LGPL-2.1-or-later. [MultimediaWiki](https://wiki.multimedia.cx/index.php/Motion_Pixels) describes additional flags, still-frame mode, motion blocks, dynamic downsampling and interlacing not implemented by the reference decoder; those modes are not claimed here. Real-file and independent writer verification remain required.

# LucasArts SANM / SMUSH video (issue #1312)

## Packet contract

The native container is distinct from the video coding. The codec tag is `sanm`. ANIM packets contain the contents of a FRME chunk, including FOBJ and palette/control chunks with big-endian 32-bit sizes; SANM packets contain the contents of a Bl16 chunk, without its eight-byte IFF chunk header.

ANIM has 1026 bytes of codec private data: little-endian subversion followed by 256 little-endian 0x00RRGGBB entries. It decodes to Indexed8 with RGB palette triplets. The canvas is 2x2 through 640x480. Each FOBJ begins with a 14-byte header: codec and parameter bytes, signed little-endian x/y, unsigned little-endian width/height, two reserved bytes and a parameter word. Codecs 1 and 3 use scanlines prefixed by a little-endian byte count; opcode length is (opcode >> 1) + 1, odd opcodes repeat a byte and even opcodes copy literals. Index zero is transparent in codec 1, opaque in codec 3. Codec 2 places individual pixels using cumulative offsets. Codec 21 alternates 16-bit skip counts and literal counts-minus-one within a length-prefixed line. NPAL sets 768 RGB bytes. XPAL commands 0/2 initialize 768 signed deltas and optionally a palette; command 1 adds deltas to fixed-point palette components with seven fractional bits and clips the displayed components. STOR/FTCH store and restore the canvas in subversion 2; earlier subversions store and replay the object with offsets.

SANM has no codec private data. It decodes to little-endian RGB565; legal dimensions are 8x8 through 800x600. A Bl16 packet has a 560-byte header, with little-endian dimensions at 8 and 12, sequence number at 16, subcodec at 18, rotation at 19, background at 32, RLE output size at 36 and a 256-entry RGB565 codebook at 40. Sequence zero initializes both reference buffers to the background. Mode 0 copies packed pixels; modes 3/4 copy reference 2/1; mode 5 byte-RLE decodes packed RGB565; mode 6 maps byte indices through the codebook; mode 8 RLE-decodes indices before mapping. Rotation 1 exchanges current and reference 2, rotation 2 exchanges the references first. Modes 1/7 interpolate quarter-resolution data; mode 2 uses recursive motion/glyph blocks.

## Observable behaviour

- Given a valid raw RGB565 packet, when decoded, then every native pixel matches its little-endian input.
- Given an RGB565 frame within the legal geometry, when encoded, then a mode-0 independent packet preserves every pixel and its timestamp. Other input pixel formats are rejected rather than quantized.
- Given an ANIM FOBJ scanline or palette chunk, when decoded, then the native indices and palette follow the rules above.
- Given a truncated header, run or chunk, when decoded, then an InvalidDataException is raised rather than reading beyond the packet.
- Given a mode not yet implemented, when decoding, then a NotSupportedException identifies that mode.

## Completion gates

Full issue scope also requires FOBJ 4/5, 23, 37, 44, 47 and 48 (including motion tables), BL16 1/2/7, all STOR/FTCH variants, PAL8 encoding, native container integration including ZNM decompression, viewer coverage and sample/oracle comparisons. These are not implied by the initial packet implementation. Do not mark the issue complete until they are implemented and independently checked.

## Provenance

Rung 1: [FFmpeg sanm.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/sanm.c), copyright 2006 Cyril Zorin and 2011 Konstantin Shishkov, LGPL-2.1-or-later. Also [SAN](https://wiki.multimedia.cx/index.php/SAN) and [SANM](https://wiki.multimedia.cx/index.php/SANM). FFmpeg has no SANM encoder; mode 0 is the simplest directly specified RGB565 encoding. No external runtime dependency is needed.

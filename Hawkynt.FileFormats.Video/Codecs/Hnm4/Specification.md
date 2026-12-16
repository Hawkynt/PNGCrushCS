# Cryo HNM4 video

Sources: [FFmpeg decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/hnm4video.c), copyright 2012 David Kment, LGPL-2.1-or-later (sourcing rung 1), and [MultimediaWiki](https://wiki.multimedia.cx/index.php/HNM4). The [FFmpeg demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/hnm.c) supplies the version byte (0x4A for 640-wide HNM4A, 0x40 otherwise).

The stream has tag HNM4 or codec ID hnm4video, positive dimensions, even height, at most 16777216 pixels (allocation guard), eight-bit indices, and one byte of codec configuration identifying the variant. Each packet is one native chunk including the eight-byte header: little-endian 24-bit length, flags byte, two ASCII chunk-ID bytes, two flag bytes. PL modifies the persistent 256-entry RGB palette without emitting a picture. Palette ranges start with index and count (zero means 256, FF FF terminates); the index wraps at 256. Six-bit components shift left by two, except HNM4A with bit 7 of header byte 7 set, which stores full eight-bit components.

IZ skips a further four-byte picture header. LZ control bits are read most-significant first from little-endian 32-bit words interspersed with literal/offset bytes. A one bit introduces a literal. Zero followed by one introduces a little-endian word: low three bits are length minus two, zero selects an extra length byte, and zero extra length ends the frame; displacement is (word >> 3) - 8192. Two zero bits introduce two more count bits (length minus two) and a byte displacement minus 256. Copies can overlap. A key picture fills both reference buffers.

IU updates the older of two buffers, then swaps them. For HNM4, the low five bits of an opcode count pairs. Zero count selects literal pair, byte skip, word skip, repeated index, or end. Nonzero count copies pairs at relative displacement 2*(word >> 1)-32768; opcode bits 5, 6, 7 select other buffer, backline, and reverse traversal respectively; bit zero of word swaps each resulting pair after the copy. Backline sources the first index at source-2*width+1 and second at source. HNM4 display rows deinterleave pairs of rows; references retain coded layout.

HNM4A uses the low six bits for column count. Zero count selects byte skip, literal vertical pair, advance one row, or end. Nonzero count copies vertical pairs at unsigned word relative displacement (subtract 65536 when bit 7 is set); bit 6 selects the other buffer. No display deinterleaving occurs.

## Observable behavior

- Given a palette packet, when decoded, no picture is returned; the next picture carries updated RGB colors.
- Given an IZ with distinct indices, when decoded in each variant, the expected display order is returned and both prediction buffers are initialized.
- Given successive IU packets, when decoded, skip retains the older destination buffer, and copy operations select the stated source buffer.
- Given an overlapping LZ backreference or pair/column copy, when decoded, the prescribed sequential copy is performed.
- Given invalid dimensions, missing version, truncated input or out-of-range operations, the decoder refuses rather than reading or writing beyond the picture.
- Given an empty packet after a picture, when decoded, the most recently displayed picture is repeated without swapping buffers.

The encoder is optional per issue #1225. FFmpeg has no HNM4 encoder. Native container integration is tracked separately in #1224; do not invent AVI/MOV/MKV tags. Independent sample comparisons and viewer integration must be verified before claiming full conformance.

The companion HNM4 demuxer (#1224) also exposes IV chunks. These are an additional, differently coded Cryo variant, not an IU alias. FFmpeg neither demuxes nor decodes IV; the decoder refuses IV by name rather than producing a misleading picture. See [ScummVM's historical support announcement](https://lists.scummvm.org/pipermail/scummvm-git-logs/2021-October/090023.html) (GPL source not reused).

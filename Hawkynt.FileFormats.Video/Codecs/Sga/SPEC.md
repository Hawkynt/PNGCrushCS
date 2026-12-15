# Digital Pictures SGA Video

Sources: [FFmpeg sga.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/sga.c) (Copyright 2021 Paul B Mahol, LGPL-2.1-or-later, sourcing rung 1), [MultimediaWiki SGA](https://wiki.multimedia.cx/index.php/SGA).

A packet includes the four-byte chunk header, four-byte timecode, flags, palette count, width and height in 8-pixel tiles, and (flag 0x80) a big-endian tile count. A frame has at most four 16-entry palettes and 255 tiles on each axis. A tile contains 32 bytes, high nibble first. Palette bitplanes are MSB-first in RGB order, three planes per channel, low significance first, each plane listing indices 15 through 0. Match FFmpeg's expansion: (v << 5) | (v << 2), not conventional 3-to-8 replication. Flag 4 places tiles before palettes; otherwise palettes precede tiles. The attribute map immediately follows the palettes (without overlapping tiles); in the reference implementation the map is read at that offset even for palette-first frames. A separate palette map uses one bit per tile for two palettes, two for three or four. A raw tile map uses BE16 entries: low nine bits are one-based tile index (clamped as in FFmpeg), bits 11/12 flip X/Y, bits 13/14 select palette.

C1 is raw. C6/C7/C8/C9/CB/CD use BE16 flag words, MSB first, zero bits for two-byte literals, one bits for references. Zero reference terminates coding and copies remaining bytes literally. C6/C8 use shift 13, bias 0; C7/C9 shift 13, bias 1; CB/CD/E7 shift 12, bias 1. Copy twice the biased count, displacement in bytes (zero means one); overlap is permitted. C8/C9/CB/CD/E7 swap adjacent nibbles on odd tile rows. E7 has three BE16 lengths (high bit raw, low 15 bits length), each independently raw or LZSS, followed by literal tail. Decoded compressed payload is limited to 65536 minus metadata bytes. Reject truncated structures, out-of-bounds references, unsupported chunk types and compressed tilemap flag 0x20 (not decoded by the FFmpeg reference). Other Sega CD/32X chunk families are outside this codec's reference scope.

Encoder: emit C6 with tile-first data, a zero-reference terminator followed by literal tile/palette/map data; no nibble swapping. Accept only exact Indexed8 input, at most 64 RGB entries in banks of 16, each channel representable by the reference expansion, no transparency, one palette bank per 8x8 tile, whole tiles, packet length fitting a 16-bit chunk size. Preserve pixel indices and supplied palette entries; absent entries are black. Frames are independent; an empty packet repeats the last successfully decoded frame, or returns no frame before the first. Output is Indexed8 with RGB palette; unused entries are black for a fresh decoder, previously decoded palette banks remain available as in FFmpeg.

## Observable behavior

- Given a packet of each supported type, when decoded, then indices and RGB palette agree with the reference layout.
- Given a tile map, when decoded, then the selected tile, flips and palette bank are applied.
- Given exact representable input, when encoded and decoded, then pixel indices and supplied colors are preserved.
- Given a truncated packet, invalid reference, non-tile geometry, unsupported palette or mixed-bank tile, then reject rather than silently quantize or overread.
- Given a fresh decoder at a complete key frame, then it decodes without prior pixel state.

Real Double Switch sample comparison, external encoder interoperability, container and viewer integration require separate validation; no external execution is claimed here.

# Beam Software VB Video

References: [FFmpeg vb.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/vb.c) (LGPL-2.1-or-later, copyright 2007 Konstantin Shishkov), [SIFF](https://wiki.multimedia.cx/index.php/SIFF), [Beam Video](https://wiki.multimedia.cx/index.php/Beam_Video). Rung 1 conversion of the decoder; independent encoder using its accepted syntax.

The codec accepts VBV1 (the SIFF tag) and textual codec id vb. The container removes the outer frame length and audio payload. A codec packet starts with LE16 flags, optional signed LE16 global x/y (bit 0), optional video chunk (bit 3), optional palette chunk (bit 4). Chunk LE32 lengths include the four length bytes. Audio and duration flags belong to the container; trailing duration data is not interpreted. Video consists of raster-order 4x4 blocks, four two-bit codes per byte, most significant first, with each group's operands interleaved before the next code byte.

* 0: copy the previous block at the global displacement.
* 1: signed four-bit x (low) and y (high) displacement added to global displacement; zero byte instead introduces 16 literal indices in row order.
* 2: one index fills the block.
* 3: low six bits select the fixed pattern table; high two bits select two literal colors (0), literal on set bits and previous on clear bits (1), previous on set bits and literal on clear bits (2), or invalid (3). Pattern bits run LSB first. Motion may wrap between rows; a four-byte reference row outside the linear image is zero-filled, as in FFmpeg. Individual pattern references outside the image use the literal.

Palette chunks give start index, count (0 means 256), and count RGB triples, with unchanged entries retained. Initially entries are transparent black, matching FFmpeg's zero palette; updated entries are opaque. A packet without video repeats the previous image (including an empty repeat packet); palette updates still apply. The reference decoder swaps buffers even without video, which can produce alternating stale frames; this implementation deliberately repeats the immediately preceding frame.

The PAL8 encoder accepts opaque Indexed8 with a valid palette and indices. It pads missing palette
entries with black and writes a full palette per packet. Key frames use literal and solid blocks,
and deltas may skip unchanged blocks. A key frame is forced at least every twelve pictures.

VBV1 version 2 writes either little-endian RGB555 operands or byte indices with a trailing
palette chunk of RGB555 words. Selecting indexed color sets the palette flag. The encoder rounds
opaque RGB input to five bits per channel and requires at most 256 of those colors in indexed
mode. Reference comparisons use the colors themselves across either wire representation.

FCP uses the indexed block coding. Its packet starts with an audio byte count, a duration in
milliseconds and a palette count, all 16-bit. A nonzero palette count is followed by a 16-bit
start index and the RGB triples. The encoder writes an empty audio field and a full palette.
FCHD flags travel with the stream. Bit 0x2000 requires four motion bytes before the picture.
FCP packet size plus its two-byte container prefix must fit an unsigned 16-bit field.

FCP and VBV1 version 2 permit an explicit millisecond duration per picture. An on-wire duration
of zero uses the reader's default of 100 ms for FCP or 80 ms for version 2. Version 1 uses its
fixed picture clock.

Invalid geometry, oversized buffers and malformed block operands are refused without committing
a partial reference frame.

## Observable behavior

* Given literal, solid, pattern, skip and signed motion blocks, when decoded, then indices match the known block contents and palette changes survive.
* Given an indexed PAL8 or FCP frame, when encoded and decoded, then indices and RGB entries are preserved exactly.
* Given a direct or indexed RGB555 request, when encoded, then the palette flag matches the request and all reconstructed colors equal the rounded input.
* Given an FCP stream with the motion flag, when encoded, then the packet keeps that header layout and its millisecond duration.
* Given an empty packet after a frame, when decoded, then the preceding pixels and palette repeat.
* Given a truncated operand, invalid pattern or invalid palette range, when decoded, then InvalidDataException is raised without committing a partial image.
* Given a fresh decoder and an encoded key frame, then it reproduces the original independently.

[NihAV Game Tool](https://nihav.org/game_tool.html) 0.6.0 independently decoded all 15 pictures in
five managed SIFF files with PCM. The files cover indexed VBV1, both RGB555 operand forms, and both
FCP motion-header layouts. RGB555 comparison uses the five high bits because the PPM exporter
zero-fills the low three bits.

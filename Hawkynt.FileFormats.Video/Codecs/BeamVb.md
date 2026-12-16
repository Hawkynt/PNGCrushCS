# Beam Software VB Video (PAL8)

References: [FFmpeg vb.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/vb.c) (LGPL-2.1-or-later, copyright 2007 Konstantin Shishkov), [SIFF](https://wiki.multimedia.cx/index.php/SIFF), [Beam Video](https://wiki.multimedia.cx/index.php/Beam_Video). Rung 1 conversion of the decoder; independent encoder using its accepted syntax.

The codec accepts VBV1 (the SIFF tag) and textual codec id vb. The container removes the outer frame length and audio payload. A codec packet starts with LE16 flags, optional signed LE16 global x/y (bit 0), optional video chunk (bit 3), optional palette chunk (bit 4). Chunk LE32 lengths include the four length bytes. Audio and duration flags belong to the container; trailing duration data is not interpreted. Video consists of raster-order 4x4 blocks, four two-bit codes per byte, most significant first, with each group's operands interleaved before the next code byte.

* 0: copy the previous block at the global displacement.
* 1: signed four-bit x (low) and y (high) displacement added to global displacement; zero byte instead introduces 16 literal indices in row order.
* 2: one index fills the block.
* 3: low six bits select the fixed pattern table; high two bits select two literal colors (0), literal on set bits and previous on clear bits (1), previous on set bits and literal on clear bits (2), or invalid (3). Pattern bits run LSB first. Motion may wrap between rows; a four-byte reference row outside the linear image is zero-filled, as in FFmpeg. Individual pattern references outside the image use the literal.

Palette chunks give start index, count (0 means 256), and count RGB triples, with unchanged entries retained. Initially entries are transparent black, matching FFmpeg's zero palette; updated entries are opaque. A packet without video repeats the previous image (including an empty repeat packet); palette updates still apply. The reference decoder swaps buffers even without video, which can produce alternating stale frames; this implementation deliberately repeats the immediately preceding frame.

Only PAL8 is supported. RGB555 (VBHD version 2), nonpositive or non-multiple-of-four dimensions and oversized buffers are refused explicitly; the encoder accepts opaque Indexed8 with a valid palette and indices, and pads unspecified palette entries with black. Truncated chunks, operands and invalid pattern methods are refused without modifying state. The encoder writes independent full-palette key frames using literal and solid blocks, and may skip unchanged blocks on delta frames; full palette is written on every encoded packet so key frames are independently decodable. No quantization or alpha loss.

## Observable behavior

* Given literal, solid, pattern, skip and signed motion blocks, when decoded, then indices match the known block contents and palette changes survive.
* Given an indexed frame, when encoded and decoded, then indices and RGB entries are preserved exactly.
* Given an empty packet after a frame, when decoded, then the preceding pixels and palette repeat.
* Given a truncated operand, invalid pattern or invalid palette range, when decoded, then InvalidDataException is raised without committing a partial image.
* Given a fresh decoder and an encoded key frame, then it reproduces the original independently.

External sample and encoder verification remain pending until run; no oracle result is claimed.

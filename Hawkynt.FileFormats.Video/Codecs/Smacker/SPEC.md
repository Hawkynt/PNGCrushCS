# Smacker video encoder

## Contract

`SmackerVideoEncoder` writes `SMK2` (or `SMK4` when the stream asks for it) — the stream private data
(four 32-bit table sizes followed by the packed trees, exactly what `SmackerWriter` puts into the file
header) and one packet per picture: a type byte (bit 0 set when a palette chunk follows), the palette
chunk, then the video bits. Pictures are 1..4096 by 1..4096 pixels and a multiple of four in both
directions; anything else is refused with `NotSupportedException` when the encoder is created.

The encoder holds every picture until `Flush`, because the four Huffman tables are stated once for the
whole file: a counting pass codes every frame into symbol counts, the tables are built from them, and a
writing pass codes every frame again with those tables.

## Bitstream as written

- **Tables.** Each of MMap, MClr, Full and Type is a sixteen-bit tree built from two byte sub-trees.
  Written: a presence bit; low-byte sub-tree (presence bit, packed preorder shape with leaf values as 8
  raw bits, padding bit); high-byte sub-tree likewise; the three cache markers as 16 raw bits each; the
  packed sixteen-bit tree whose leaves are coded through the two byte sub-trees; a padding bit. A table
  whose only value is zero is written absent (one zero bit) and stated as 16 bytes; a present table is
  stated as `(nodes + 3) * 4` bytes, the convention every real file follows.
- **Cache.** Every table keeps a three-entry most-recently-used list reset to zero at the start of each
  frame. The encoder counts, for every value it codes, whether it sits in the list and at which slot; the
  three markers are the three smallest values never coded directly, and become leaves only where they are
  cheaper than the direct leaf. When fewer than three values are free the cache is not used.
- **Code lengths.** Huffman codes limited to 32 bits (sixteen-bit tree) and 16 bits (byte sub-trees) by
  halving the counts and rebuilding. Real files peak at 23 and 14.
- **Blocks.** 4x4 blocks in raster order, grouped into runs of one type (run lengths 1..59, 128, 256,
  512, 1024, 2048; greedy split). A non-key frame codes blocks equal to the previous picture as skip;
  a one-colour block as solid; a two-colour block as mono (MClr: low byte the top-left colour, high byte
  the other; MMap bit set for the other); anything else as full. In `SMK4` a full block that is four flat
  quadrants is coded with the quadrant shape and one whose rows repeat in pairs with the doubled-row
  shape, both of which `SMK2` lacks.
- **Palette chunk.** Length byte in four-byte units including itself, then blocks: `1ccccccc` keep the
  next `c + 1` entries, `01cccccc` + source copy `c + 1` entries from the previous palette, `00rrrrrr g b`
  one new colour with six-bit components. The first frame always carries one; later frames only when the
  palette changed.

## Input

`Indexed8` is coded index for index; the palette is mapped to six bits per component through the
nearest step of the fixed ladder FFmpeg's demuxer widens six-bit values with, so any palette Smacker
produced survives exactly. Other formats are taken as RGB: a frame with at most 256 distinct colours
after the ladder is coded exactly, reusing entries of the previous frame's palette so unchanged blocks
remain skippable; more colours are reduced by median cut (`ColorQuantizer`), the one lossy step.

## Refused / not produced

- Widths or heights not a multiple of four (the decoders refuse those streams too).
- A table that would need all 65,536 values as leaves (no free value for the markers).
- The header's Y-interlace and Y-double flags (display hints for a picture stored at half height) are not
  set; pictures are coded at the size given.
- Smacker's DPCM audio is not encoded.

## Verification

- This package's `SmackerVideoDecoder` (round trips of every block type, both versions, palette deltas).
- FFmpeg 9.0 `smackvid` decoding `.smk` files written by `SmackerWriter`, asked for `pal8`: indices and
  palette equal the input (`SmackerVideoEncoderTests`, CI when FFmpeg is installed).
- Opt-in (`SMACKER_SAMPLES`): nine public films from samples.ffmpeg.org (SMK2 and SMK4, 1 to 787 frames), decoded
  here, re-encoded and decoded by FFmpeg, equal the original decode index for index and entry for entry.

## Sources

- FFmpeg `libavcodec/smacker.c`, `libavformat/smacker.c` (LGPL-2.1-or-later, rung 1) — the bitstream the
  decoder already follows; the encoder is written for this package as its inverse, no code converted.
- RAD Game Tools' Smacker format description (background).

# SGI RLE 8-bit (rle1)

Rung 1: converted from Peter Ross's LGPL-2.1-or-later FFmpeg `libavcodec/sgirledec.c` (raster order,
the two run kinds and the RBG323-to-BGR8 permutation); `Codecs/SgiRle.md` and the notice beside it
carry the details. Pictures come out as their native BGR8 bytes, held as `Indexed8` under a fixed
palette, so the comparison is free of any RGB conversion.

Measured against FFmpeg n9.1's `bgr8` output: all 40 pictures of each of `mag.qt` and `teapot.qt`
(320x240, `samples.ffmpeg.org/V-codecs/rle1/`) are identical. FFmpeg has no rle1 encoder, so the
encoder is the package's own: ten pictures of `mag.qt` re-encoded into QuickTime decode in FFmpeg to
the same bytes as here, and those equal the source's. 300 rounds of byte corruption over `teapot.qt`'s
packets gave only clean refusals.

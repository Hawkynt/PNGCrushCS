# Pinnacle TARGA CineWave YUV16 (Y216)

Uncompressed 14-bit-in-16-bit packed YUV 4:2:2 (`Y216`) decoder and encoder for QuickTime/MP4,
cross-checked against FFmpeg's LGPL-2.1-or-later `targa_y216dec.c`. Rows are padded to 4-pixel
alignment, samples are stored little-endian (`U, Y0, V, Y1`) with the 14-bit value in the low bits,
and decoded to `Yuv422P16` via `(v << 2) | (v >> 14)`. QuickTime/MP4 clips written via `Mp4Writer`
decode sample-exactly in FFmpeg.

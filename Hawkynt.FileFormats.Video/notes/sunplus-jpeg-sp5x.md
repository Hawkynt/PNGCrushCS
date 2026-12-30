# Sunplus JPEG (SP5X)

Rung 1: the LGPL-2.1-or-later [FFmpeg SP5X decoder](https://ffmpeg.org/doxygen/trunk/sp5xdec_8c_source.html)
and its [fixed tables](https://www.ffmpeg.org/doxygen/trunk/sp5x_8h_source.html), constants copied
exactly. A packet is 14 bytes of unknown meaning, skipped, then a baseline 4:2:0 JPEG scan without
byte stuffing; the decoder rebuilds the JPEG around it with the index-5 (Q60) quantisation tables and
the standard Huffman tables and hands out full-range `Yuv420P8`. See [packet specification](../Codecs/SP5X.md).

Measured against FFmpeg n9.1's `yuvj420p` output on `sp5x_problem.avi` (10 pictures) and
`img_0020.avi` (154 pictures), both 320x240 `SP54` from `samples.ffmpeg.org/V-codecs/SP5x/`: no sample
differs by more than 1, PSNR 56.1 dB and 67.3 dB, 17 of the 164 pictures identical. The difference is
the inverse DCT's rounding, FFmpeg's and this package's being different conforming integer transforms.
FFmpeg has no SP5X encoder; twenty pictures of `img_0020.avi` re-encoded into AVI decode in FFmpeg to
pictures within 1 of this decoder's (PSNR 65.4 dB). 300 rounds of byte corruption over
`sp5x_problem.avi`'s packets gave only clean refusals.

Not claimed, for want of any description or sample: the other tags MPlayer lists (`SP53`, `SP55` to
`SP58`), per-frame quality selection, 4:2:2, and what the 14-byte prefix holds; the encoder writes it
as zeros.

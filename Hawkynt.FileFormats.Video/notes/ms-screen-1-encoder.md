# MS Screen 1 encoder

Lossless palettised arithmetic-coded encoder for `MSS1`, cross-checked against FFmpeg's
LGPL-2.1-or-later `libavcodec/mss1.c` and `libavcodec/mss12.c`. Key frames carry the palette update
and recursively split non-uniform regions; inter frames carry the minimal changed bounding rectangle.
Every encoded key and inter frame decodes pixel-for-pixel identically in FFmpeg and `Mss1VideoDecoder`.

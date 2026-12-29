# MS Expression Encoder Screen (MTS2)

Sourcing rung 1: converted from FFmpeg's LGPL-2.1-or-later `libavcodec/mss4.c`
and `mss34dsp.c` (Konstantin Shishkov, 2012); fixed JPEG AC/quantisation tables
are Annex K values. See the [packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Mts2/SPEC.md)
and the notice beside the implementation. The decoder returns native 8-bit
YUV444, with 4:2:0 DCT chroma expanded by replication. The encoder writes the
quality-100 vector subset, including escapes, skips and repeat frames, using
the shared MSB-first writer. RGB24 input is converted to BT.601 limited-range YUV.
DCT output is not written. Narrow coded rasters update only their macroblock columns;
invalid packet geometry and pictures with padded area greater than 64 Mi pixels are refused.

Constructed tests exercise odd dimensions, one-pixel and 1080p pictures, DCT
zero coefficients and DC quantisation, vector row selectors, quality-dependent literals,
ASF inter frames, narrow coded rasters and transactional truncation handling.
EncoderOracleTests compares a generated AVI to FFmpeg's native yuv444p output.
The real-film test reads ScreenCapture.xesc and sample.xesc from
https://fate-suite.ffmpeg.org/mts2/ through MTS2_SAMPLES. Against FFmpeg n9.1's
mss4 decoder (yuv444p), all 128 pictures of ScreenCapture.xesc and all 17 of
sample.xesc agree sample for sample. Ten pictures of ScreenCapture.xesc
re-encoded into AVI decode in FFmpeg identically to this decoder and equal to
the source pictures.

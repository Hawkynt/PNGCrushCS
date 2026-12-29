# Bitmap Brothers JV container

Rung 1: FFmpeg `libavformat/jvdec.c` and `libavcodec/jvdec.c` (Peter Ross, LGPL-2.1-or-later). Constructed indexed PCM8 and palette fixtures cover packet copy and truncation; an external FFmpeg RGB24 check uses a solid-colour packet. Neither real-file comparisons nor external checks have yet been executed. MultimediaWiki's palette ordering conflicts with the FFmpeg decoder; the latter is followed. Pixel coding belongs to #1203.

The opt-in `JV_SAMPLE_DIR` comparison covers the published E_INTRO.JV corpus via ffprobe, FFmpeg frame hashes and PCM, but has not been executed.

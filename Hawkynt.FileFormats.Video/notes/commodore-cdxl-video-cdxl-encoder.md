# Commodore CDXL Video (`CDXL`) encoder

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavcodec/cdxl.c` and `libavformat/cdxl.c`) and Rung 4 (MultimediaWiki CDXL).
Writes 6-bit (64-colour) standard bit-planar frames with a 12-bit (`0x0RGB`) palette, 16-bit big-endian plane words, and the
32-byte per-frame `CDXL` chunk header in `ContainerPrivateData` so `CdxlWriter` emits self-contained multi-frame `.cdxl`
files. Verified pixel-for-pixel against both `CdxlVideoDecoder` and live `ffmpeg`.

# TDSC (`TDSC`) encoder

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavcodec/tdsc.c`).
Writes lossless zlib-compressed raw BGR24 tiles (`0x54445343` header + `0x54494C45` raw-tile entries) onto a persistent
canvas, emitting all tiles on key frames and only changed tiles on inter frames. Verified pixel-for-pixel against both
`TdscVideoDecoder` and live `ffmpeg` in AVI.

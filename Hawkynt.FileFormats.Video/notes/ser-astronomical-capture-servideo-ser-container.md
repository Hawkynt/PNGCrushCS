# SER astronomical capture (`SerVideo`, `.ser`) container

Sourcing: Rung 1 (FFmpeg LGPL-2.1-or-later `libavformat/serdec.c`) and Rung 3 (SER Format Specification v3).
Reads and writes the 178-byte `LUCAM-RECORDER` header, raw frame payloads (8/16-bit mono, RGB, BGR, and Bayer RGGB/GRBG/GBRG/BGGR
with SER v3's inverted `LittleEndian` flag verified against live `ffprobe`: `0` = little-endian 16-bit, `1` = big-endian
16-bit), and optional trailing 64-bit UTC 100-ns per-frame timestamps. Verified against live `ffmpeg`/`ffprobe`.

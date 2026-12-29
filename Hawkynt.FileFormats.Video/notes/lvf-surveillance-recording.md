# LVF surveillance recording

- Source: FFmpeg `libavformat/lvfdec.c`, LGPL-2.1-or-later, copyright 2012 Paul B Mahol (rung 1). The wire specification records the source blob and known fields. The implementation adds bounded best-effort packet resynchronization.
- Synthetic tests cover mixed streams, raw tags, unsigned PTS, key flags, a 4 KiB zeroed region, impossible lengths and truncated tails. The opt-in `LVF_SAMPLES` test compares raw demux packet hashes, sizes, timestamps and flags to ffprobe. Measured on the public sample https://samples.ffmpeg.org/camera-dvr/test.lvf against FFmpeg n9.1: all 630 complete packets match in stream, size, SHA-256, PTS and key flag; the file ends inside a 631st packet, which FFmpeg returns flagged corrupt and this reader omits.
- Read-only per #1453: no recorder-compatible muxer or proprietary index/metadata layout documented. No external runtime dependency.

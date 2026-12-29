# HXVS / HXVT IP camera recording

Sourcing rung 1: FFmpeg's LGPL-2.1-or-later `libavformat/hxvs.c` (Zhao Zhili,
2025); the wire layout and behavior are documented in
[FORMAT.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Hxvs/FORMAT.md).
Synthetic tests cover both headers, packet boundaries, interleaved audio, timestamps,
key flags, index seeking, invalid offsets, and recovery after 4 KiB of damage.
No recorder writer is supported. The actual HXVT recording used by FFmpeg FATE
was inspected independently: all 36 video and 150 audio reference packet PTS,
sizes, Adler-32 checksums and key flags agree with the documented grouping rules.
The opt-in managed test uses HXVS_FATE_SAMPLE; execution and real-picture decode
remain unverified. A constructed AVC packet-copy FFmpeg test and a viewer open /
conversion test also exist.

# MSN TCP webcam stream

Rung 1: Ramiro Polla's LGPL-2.1-or-later [FFmpeg demuxer](https://ffmpeg.org/doxygen/trunk/msnwc__tcp_8c_source.html)
defines the 24-byte record framing, ML20 tag and millisecond clock. See
[the framing specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/MsnwcTcp/SPEC.md).
The [public ML20 corpus](https://samples.ffmpeg.org/V-codecs/ML20/) includes four CAM recordings.
Synthetic vectors cover both dimensions, timestamps, flag bits and damaged headers. The
optional ffprobe comparison uses packet size, timing, flags and payload hashes; results have not
yet been measured against the corpus. No muxer or codec decoder is claimed, and a valid header
cannot reveal corruption inside its payload. The generated API reference is sourced from the
reader's XML documentation.

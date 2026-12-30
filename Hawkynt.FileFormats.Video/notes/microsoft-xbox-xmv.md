# Microsoft Xbox XMV

- Source: FFmpeg `libavformat/xmv.c`, LGPL-2.1-or-later, Sven Hesse and Matthew Hoops 2011 (rung 1); see [Formats/Xmv/SPEC.md](../Formats/Xmv/SPEC.md). The video is plain WMV2: the demuxer turns each little-endian 32-bit word around and rewrites XMV's coding-tool word into the four-byte WMV2 extension header, so the existing WMV2 decoder needed no change.
- Opt-in `XMV_SAMPLES`, FFmpeg n9.1, 16 public films (Monopoly, Thrillville, Xiaolin Showdown from samples.ffmpeg.org; three dexvert logos): all 7,841 demuxed packets match ffprobe's in stream, size, SHA-256, video PTS and key flag, and all 3,728 decoded pictures match FFmpeg's `yuv420p` byte for byte. `logos2p.fmv` has a frame overrunning its packet; both readers drop the rest of that packet and continue.
- Audio (Xbox IMA ADPCM, PCM) is exposed, not decoded. The writer (one picture a packet, at most one track) is checked by FFmpeg decoding its output to the same pictures as this package's decoder.

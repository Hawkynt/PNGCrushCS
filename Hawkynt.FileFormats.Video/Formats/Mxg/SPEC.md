# Mobotix MxPEG clip (.mxg)

Sources: [vendor frame layout](https://developer.mobotix.com/docs/mxpeg_frame.html), [MXF](https://developer.mobotix.com/docs/mxf.html), [audio](https://developer.mobotix.com/docs/audio.html), [FFmpeg demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/mxg.c) (LGPL-2.1-or-later, rung 1), [FATE sample](https://fate-suite.ffmpeg.org/mxpeg/m1.mxg).

* Clip consists of JPEG marker streams without HTTP framing. SOI (FFD8) through EOI (FFD9) inclusive is a video packet; length-bearing markers use a big-endian length including the length itself, not the marker. FF00 stuffing and restart markers do not delimit frames.
* COM (FFFE) payload beginning MXF contains a little-endian 64-bit timestamp at payload offset 8, microseconds since epoch. PTS and DTS are identical. Missing timestamps remain unknown; never inherit a timestamp from a damaged previous frame.
* COM MXM indicates a tile mask; absent mask and present DQT, DHT and SOF mark a standalone full frame. Conservatively mark masked or table-dependent frames non-key. The decoder owns the actual tile reconstruction and tables. SOF states picture dimensions; absent values remain unknown.
* APP13 (FFED) outside or inside frames carries 4-byte little-endian duration, 8-byte timestamp, then G.711 A-law mono 8000 Hz sample bytes. Emit audio in marker encounter order, preserving the video window exactly, as FFmpeg does. Both streams use 1/1000000 time base; audio stream is declared even if empty, as FFmpeg does. No global frame rate, index, or duration is declared.
* Identify only a structurally reached MXF comment within a JPEG frame; plain JPEG is not a clip. Registry probing is limited to its standard header window; full opening can look further. Do not treat signatures inside length-delimited payloads as markers.
* Recover from invalid marker lengths by scanning again, discard unfinished frame on next SOI, and discard incomplete tails. Recovery of entropy corruption without structural markers belongs to the codec. Unknown comments and JPEG segments remain in packet bytes.
* Read-only per #1465 explicit Writing scope. No writer/oracle attribute, no invented recorder metadata, no index or HTTP live transport. MxPEG decoding/viewer playback requires the separate codec implementation (#1464).

## Observable behaviour

Given a full frame followed by APP13 and a sparse frame, when demuxed, then exact byte windows, stream IDs, timestamps, duration and conservative keyframe flags are returned in order. Given a false marker inside a segment or stuffed entropy, then it cannot split the frame. Given an incomplete or damaged frame followed by a valid SOI, then the next complete frame is returned. Given generic JPEG bytes, then signature probing and opening reject them. Given a clip, then the registered container is read-only.

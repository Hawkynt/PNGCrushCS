# Kega Game Video (KGV1)

References: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Kega_Video), [FFmpeg kgv1dec.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/kgv1dec.c) (Daniel Verkamp, 2010, LGPL-2.1-or-later; sourcing rung 1), [FATE](https://fate-suite.ffmpeg.org/kega/) and [sample corpus](https://samples.ffmpeg.org/V-codecs/kgv1/).

AVI compression and handler are KGV1 (case-insensitive). VFW-compatible Matroska can carry the same bitmap header. A packet starts with two unsigned bytes: width and height in eight-pixel units minus one. Legal dimensions are 8 through 2048, multiples of eight. The header overrides container dimensions; a size change discards reference history. Pixels are in display order, RGB555 with red in bits 10–14, green 5–9 and blue 0–4. The public image model has no RGB555 layout; RGB24 expands each channel by bit replication, preserving every native sample.

Read little-endian 16-bit words until width × height pixels are produced:
- bit 15 clear: literal RGB555.
- high three bits 100: copy two pixels; 101: three; 110: four plus the following unsigned byte. Distance is one plus the low 13 bits; overlapping copies advance one pixel at a time.
- high three bits 111: previous-frame copy of three plus the low ten bits. Bits 10–12 select one of eight offset slots, reset for each packet. First use reads a three-byte little-endian unsigned offset. Source index is (output index + offset) modulo frame pixel count. Source and destination runs must not cross the frame end.

Given a complete packet, decoding yields exactly one frame. Given an empty packet after a frame, repeat it; before any frame, return no picture. Given truncated or out-of-bounds coding, reject with InvalidDataException and retain the last successful reference. A previous-frame code without a same-size reference is rejected (unlike FFmpeg's zero-initialized concealment). Extra bytes after a complete frame are ignored. A new decoder can start at any independently coded key frame.

The encoder writes fixed legal dimensions, literals, same-frame distance-one runs and same-position previous-frame copies. Other distances are legal but are not required for interoperability. It writes periodic independent key frames to bound seek dependencies. RGB24-compatible input is reduced to five bits per channel; this is lossless at native RGB555 precision, not for arbitrary RGB24. Alpha is not stored. Unsupported deeper or YUV input is refused. No metadata or other depths are defined.

Behavioral tests cover literals, all four copy forms, reused and wrapped reference offsets, missing/truncated references, packet geometry, empty packets, keyframe starts, minimum and large dimensions, illegal sizes and RGB555-exact encode/decode. External tests mux AVI and compare native words with FFmpeg; public corpus validation is separate from constructed cases.

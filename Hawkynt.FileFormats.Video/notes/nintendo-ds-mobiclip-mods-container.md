# Nintendo DS Mobiclip MODS container

The packet framing, 8.24 frame rate, keyframe table and opaque payload walk
follow FFmpeg's LGPL-2.1-or-later [MODS demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/mods.c).
The compatible [mobipeg muxer](https://github.com/quatric/mobipeg/blob/master/libavformat/modsenc.c)
documents the header-done marker, four-byte hardware alignment and maximum
record length. No dependencies were added. Synthetic tests exercise the
wire layout, keyframe seeking, malformed records, truncated-file recovery
and byte-exact remuxing.
Header and packet geometry for five N2/N3 retail/SDK cuts was independently
inspected in the [mobipeg sample corpus](https://github.com/quatric/mobipeg/tree/master/tests/mobiclip/samples).
The samples are not redistributed. Set MODS_SAMPLE_DIR to that directory
for optional packet-copy and FFmpeg RGB24 comparisons. No decoded pixel/PCM
measurements have been performed. Inline audio is carried with video, not exposed as independently
decoded packets; the decoder's exact consumption is needed to separate it.
The writer's oracle remains None.

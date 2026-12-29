# NuppelVideo / MythTV NUV

Wire framing follows FFmpeg's LGPL-2.1-or-later `libavformat/nuv.c` (rung 1); VLC was consulted for index field offsets only. Constructed packet-copy cases cover both signatures, native framing, MPEG-4, PCM/MP3, text and truncated payloads. An external FFmpeg PCM test reads the muxer's audio back bit-exactly; RTJPEG/LZO pictures are covered under NuppelVideo RTJPEG above. Real corpus comparisons remain unmeasured. See [SPEC.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Nuv/SPEC.md).

MythTV Q/K seek structures and original recorder sync offsets were checked against `fixes/0.22` `format.h` and `NuppelVideoRecorder.cpp` (wire facts only). Constructed tests cover valid and damaged Q tables; no claim about real indexed recordings until corpus measurements run.

The muxer generates R and S/V records at safe keyframes, and a sparse Q table for MythTV using the original recorder's offset convention and nominal keyframe distance. It never copies stale file offsets or invents K corrections. Generated-index and dynamic S/M refusal cases are included.

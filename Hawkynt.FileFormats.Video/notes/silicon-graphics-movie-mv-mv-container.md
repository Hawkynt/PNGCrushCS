# Silicon Graphics Movie (`Mv`, `.mv`) container

Rung 1 conversion of FFmpeg's `libavformat/mvdec.c` (Peter Ross, LGPL-2.1-or-later), see
`Formats/Mv/SPEC.md` and `Formats/Mv/THIRD-PARTY-NOTICE.FFmpeg-MV.txt`. Versions 2 and 3 are read and
written; version 2 for ARGB, version 3 for ABGR and the other supported tags. MVC1, MVC2, SGI RLE and
Motion JPEG are carried as packets for their codecs; raw ARGB/ABGR has a managed codec. Unknown
compression is named on demux and refused on mux. Title, comment and the version-3 textual parameters
are kept; reserved binary bytes and duplicate parameter names are not.

Measured against FFmpeg n9.1 on all eleven files of `samples.ffmpeg.org/sgi/` and FATE's `mv/`
(versions 2 and 3; MVC1, MVC2, SGI RLE, Motion JPEG, raw ABGR, with and without 16-bit sound; the
`MV_SAMPLES` explicit test): stream kinds, sizes, time bases, sample rates and channel counts agree,
and every packet FFmpeg hands out agrees in size, SHA-256, timestamp and keyframe flag. Remuxing each
file through the writer gives a file whose `ffprobe` packet hashes and stream parameters equal the
original's. The two raw-video files, `newmovie.mv` and `splat.mv` (bottom-up), decode to the same
RGB24 pixels as in FFmpeg, all 72 pictures, and FFmpeg decodes what the raw encoder writes into MV
exactly.

Two places differ from FFmpeg, both on purpose. IRIX writes version-3 numbers such as `SAMPLE_RATE` as
`16000.000000`; FFmpeg reads them with `strtol`, and so does this reader now. And FFmpeg's demuxer stops
the whole file as soon as one stream's directory runs out, so of `12345.mv`'s 225 pictures it hands
out the first 60, as many as there are sound packets; this reader hands out every directory entry. The
reported picture sizes of MVC1 and MVC2 streams also differ from `ffprobe`'s, which shows what FFmpeg's
decoders round them to (MVC1 up, MVC2 down, to a multiple of four), not what the file states.

Not supported: version 1 and several tracks of one kind, which no description or reference covers.
Version-3 signed 8-bit PCM has no reader outside this package.

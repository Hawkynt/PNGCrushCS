# KUX (Youku) — demux contract

The publicly implemented KUX envelope is described by [FFmpeg's KUX demuxer](https://ffmpeg.org/doxygen/trunk/libavformat_2flvdec_8c_source.html) and its [2019 introduction](https://ffmpeg.org/pipermail/ffmpeg-cvslog/2019-April/117359.html) (rung 1, LGPL-2.1-or-later). FFmpeg documents KUX as an FLV variant. No public vendor specification or redistributable real recording was located.

- Given the five-byte signature `4B 44 4B 00 00`, the registry recognizes KUX independently of extension. Other signatures are not KUX.
- The FLV header begins at absolute file offset `0xE40000`. Its big-endian data offset at header + 5 is an **absolute** file position (FFmpeg seeks from the beginning of the file), pointing to the initial PreviousTagSize. The offset must lie after the embedded header and leave room for that four-byte field. Reject a missing/truncated header or invalid offset. Do not search arbitrary offsets or interpret the opaque prefix as encrypted packet data.
- Given a valid envelope and ordinary FLV v1 tags, the existing FLV demuxer supplies streams, metadata, codec private data, packet bytes, millisecond DTS, composition-adjusted PTS, key-frame flags and per-stream enumeration. No prefix bytes become packets. Packet data remains a window onto the input array.
- Given damage to a tag's length, refuse truncated data using the existing FLV reader's bounds checks. No reliable KUX-specific sync marker or proprietary index is documented; arbitrary damage recovery, encrypted/filtered payloads, enhanced FLV headers and proprietary prefix interpretation are not claimed. FLV keyframe flags permit the viewer's normal packet-based stepping; no independent KUX index API is supplied.
- Writing is explicitly read-only in issue #1449: no documented Youku-compatible prefix writer or consumer. Do not register a KUX muxer; conversion out uses existing registered muxers and supported codecs.
- Constructed fixtures reproduce the public probe/offset contract; they are not genuine Youku recordings. External packet comparison must use FFmpeg's `kux` input format; real-recording variants and vendor playback remain unverified.


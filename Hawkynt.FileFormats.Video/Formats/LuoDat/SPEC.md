# Luo CCTV DAT (read-only)

Source: [FFmpeg luodatdec.c](https://ffmpeg.org/doxygen/trunk/luodatdec_8c_source.html), copyright 2020 Paul B Mahol, LGPL-2.1-or-later (rung 1). The reference source blob is c166ad71f074de2798b7599a83e8092bb4477608. No vendor specification is known.

## Layout

All numeric fields below are little endian. Probe requires at least 0x2080 bytes, ASCII `luo ` at zero, ` oulliu ` at 0x1ffc, nonzero channel ID at 0x2004 and ` uil` at 0x207c. The first 128-byte record starts at 0x2000, overlapping the second signature.

| Record offset | Size | Meaning |
| --- | --- | --- |
| 0 | 4 | ASCII `liu ` |
| 4 | 4 | camera ID (not the stream ordinal) |
| 8 | 4 | width |
| 12 | 4 | height |
| 16 | 4 | frames per second |
| 36 | 4 | key flag (1 means key) |
| 44 | 4 | recorder index, not used to route packets |
| 52 | 8 | signed PTS in units of 1/fps |
| 60 | 4 | payload length; zero terminates |
| 64 | 64 | undocumented header bytes |
| 128 | length | opaque H.264 bytes |

Unlisted fields are not interpreted. Streams are numbered in order of first appearance, with first-record dimensions and time base. No DTS, duration, audio layout, bit depth, metadata or on-disk seek index is defined by the reference. The reader does not infer a shared camera clock or invent missing timestamps. Packet walking returns memory slices, in storage order, with stream filtering.

For recovery, if a record marker or header is invalid or its payload extends beyond the available bytes, scan forward for a complete plausible record (marker, positive dimensions and rate, bounded positive size, and trailing header marker). A zero-sized record at an expected boundary ends the walk; a truncated tail is not emitted. Damage inside a structurally intact payload cannot be detected reliably. This recovery is an extension to the FFmpeg demuxer, which stops on invalid markers.

## Behaviour

- Given a valid recording with interleaved channel IDs, when opened, then streams appear in first-seen order and packets retain original payload, PTS and key flag.
- Given an arbitrary .dat or a short probe, when detected, then the Luo reader is not selected by extension alone.
- Given a damaged record header followed by a plausible complete record, when walked, then recover the latter without allocating from the corrupt size.
- Given a truncated final record, when walked, then no partial payload is returned.
- Given a recording, when querying available writers, then no Luo writer is offered: proprietary framing is not documented for creation, no writer oracle exists.

The [independent layout notes](https://github.com/tracewind-world/multicam-dump-player/blob/a52da4794958619d31e6aaa35a9d972419b97899/docs/FORMAT.md) confirm Annex B and first-seen camera order. They report 2107 complete records, 16 cameras, 352×288 at 16 fps for [file0000.dat](https://github.com/tracewind-world/multicam-dump-player/blob/a52da4794958619d31e6aaa35a9d972419b97899/samples/file0000.dat). Direct inspection of the pinned sample (Git blob c0a45b7d1f40817767aee9c841381da978d091e9) confirms 8,388,608 bytes, 2,107 complete records, 66 key flags, Annex B prefixes and trailing ` uil` markers on all records, and a zero-size terminator at byte 8,388,082. The first six packet sizes are 42895, 2464, 2079, 3879, 1988, 2897, with PTS 1310209 through 1310214. These observations are from an independent byte-level inspection, not execution of this reader or ffprobe. The sample is not redistributed here; the original repository states permission for use there. Set `LUODAT_SAMPLES` to a directory of local sample files to run the optional ffprobe comparison. Use `-fflags +noparse+nofillin` to compare raw demux metadata rather than codec-derived timestamps or key flags.

The [camera-dvr directory](https://samples.ffmpeg.org/camera-dvr/) does not list a Luo DAT file at its top level. An alternative real sample is described by [Tracewind](https://tracewind.world/formats/open-multi-camera-dat-dump/), with 16 H.264 streams; independent comparison remains required. Synthetic tests exercise the known layout only.

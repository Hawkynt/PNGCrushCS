# IndigoVision 8000 (IV8) recording

Scope: read-only, as specified by issue #1443. The reference is FFmpeg's [iv8.c](https://ffmpeg.org/doxygen/trunk/iv8_8c_source.html), LGPL-2.1-or-later, copyright 2009 Michael Niedermayer. The source blob consulted is `635675cdc7ee8c0c57fcae2aafb779e5b8cc3789`. Its [FATE regression](https://github.com/FFmpeg/FFmpeg/blob/master/tests/ref/fate/iv8-demux) uses [iv8/zzz-partial.mpg](https://fate-suite.ffmpeg.org/iv8/zzz-partial.mpg); the public [camera recording](https://samples.ffmpeg.org/camera-dvr/zzz.mpg) is also listed. No vendor specification or writer is known.

## Wire layout

There is no global header in the reference implementation. Each record has a 16-byte header, all multibyte fields big-endian.

| Offset | Width | Meaning |
| --- | --- | --- |
| 0 | 2 | Record type: 0x0101 video, 0x0102 skipped by FFmpeg (meaning unknown) |
| 2 | 2 | Size, including the final 12 header bytes but not the first four |
| 4 | 2 | Flags; bit 0x0080 ends a video frame |
| 6 | 2 | Packet sequence number |
| 8 | 4 | Presentation timestamp, 90,000 ticks/second (signed interpretation matches reference demuxer) |
| 12 | 4 | Unidentified field |

Payload size is size minus 12, at least one byte. Concatenate video payloads until the end flag; take PTS from the first video record. Type 0x0102 does not complete a frame, even when its end bit is set. No DTS, duration, audio codec, on-disk index or other metadata fields are identified. Do not invent them. One stream, MPEG-4 Part 2 (`mp4v`); derive keyframe status from the MPEG-4 VOP, and dimensions/fixed frame rate where available from its first completed access unit using the existing elementary-stream parser. FFmpeg's codec parser may infer additional timing or split access units; that is not container metadata.

## Observable behaviour

- Given the known six-byte probe signature (01 01 03 B8 80 60), detect IV8 irrespective of extension. Given unrelated bytes, do not detect IV8 merely by extension. Explicit opening accepts a structurally valid first video record even if its length differs from the observed sample.
- Given consecutive fragments and intervening type 0x0102 records, emit exactly the concatenated video bytes with the first fragment's PTS, preserving the original fragment offsets where fragmented.
- Given an I-VOP or P-VOP, identify its keyframe status independently of the transport end flag.
- Given an invalid record boundary, discard any incomplete frame and scan forward for a plausible complete video record with the observed RTP flag pattern (0x8060 or 0x80E0) and an MPEG-4 start code at the payload start. Continue from that record. This is best-effort recovery, not an independently established sync word; payload corruption with otherwise valid headers cannot reliably be detected. If no recovery boundary exists, reject malformed/truncated records. Reject unfinished frames at EOF.
- Given a valid recording, repeated enumeration yields the same packets without caching the complete packet list. Unknown record types are treated as damage, not guessed to be audio.
- Given a request to mux IV8, refuse through the registry: the issue explicitly declares the proprietary recorder format read-only. No consumer or reference writer is known. Unknown type 0x0102 records are deliberately not exposed as audio; no audio mapping is evidenced. No index or native random access is documented.

## Validation

Constructed byte fixtures exercise the probe, fragmentation, timestamps, end flags, skipped records, malformed sizes, resynchronization and truncation. An independently decoded constructed clip exercises the external reader when FFmpeg is installed. The opt-in regression test uses the first 23 complete packets of the published FATE fixture, comparing size, Adler-32 (seed zero), relative PTS and keyframe flags. Set `IV8_FATE_SAMPLE` to the downloaded fixture and run the Regression category. This comparison has not yet been executed; the truncated tail is deliberately excluded. Recorder-specific metadata and real playback remain unverified. The FATE reference reports MPEG-4, 704x576, time base 1/90000; it is not evidence that every IV8 recording has that geometry or frame rate.

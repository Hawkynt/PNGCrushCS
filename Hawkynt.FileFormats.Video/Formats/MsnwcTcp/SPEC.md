# MSN TCP webcam stream

Reference: [FFmpeg msnwc_tcp.c](https://ffmpeg.org/doxygen/trunk/msnwc__tcp_8c_source.html), Ramiro Polla (2008), LGPL-2.1-or-later, sourcing rung 1. Public corpus: [ML20](https://samples.ffmpeg.org/V-codecs/ML20/).

A capture is a sequence of 24-byte little-endian headers immediately followed by opaque Mimic payloads. There is no global header.

| Offset | Type | Meaning |
| --- | --- | --- |
| 0 | uint16 | Header size, 24 |
| 2 | uint16 | Width (160 or 320) |
| 4 | uint16 | Height (120 or 240 respectively) |
| 6 | uint16 | Flags; bit zero denotes key frame; other bits unknown |
| 8 | uint32 | Payload length, nonzero |
| 12 | 4 bytes | ASCII ML20 |
| 16 | uint32 | Unknown; ignored |
| 20 | uint32 | Timestamp in milliseconds |

Given a valid header, detection checks the size, dimensions, tag and nonzero payload length; the probe may find it after a connection preamble (e.g. connected CRLF CRLF) or capture junk. Detection only sees the registry's first 4096 bytes; opening directly scans the entire capture for the first complete packet. A probe need not include the entire payload.

Given a valid capture, demux exposes exactly one video stream, tag ML20, dimensions from the first complete header, time base 1/1000, unknown frame rate and duration. Each packet is a memory slice with identical unsigned timestamp as PTS and DTS and key flag from bit zero only. Unknown header flags and the reserved word are not interpreted. No audio or index exists. Resolution changes remain in the coded packets; stream dimensions describe the initial frame. The demuxer does not inspect the codec to infer keyframes.

Given junk or an invalid/incomplete header or out-of-bounds payload, scan forward byte by byte for the next complete plausible header; skip unrecoverable trailing bytes, but reject a capture without any complete packet. Payload corruption with an otherwise valid header is not detectable from this framing. Recovery is heuristic (no checksum), never allocates from a declared length and does not search inside valid payloads.

Writing is explicitly out of scope (issue #1468 read-only, no reference muxer/recorder consumer). Pixel decoding is separate (issue #1460). No save-to-format or pixel playback claim is made. Real corpus comparisons can be run with ffprobe; constructed fixtures test framing independently of codec decoding.

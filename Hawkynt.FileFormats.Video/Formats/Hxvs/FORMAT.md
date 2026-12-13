# HXVS / HXVT IP camera recording

Read-only container specification, derived from FFmpeg's LGPL-2.1-or-later
[libavformat/hxvs.c](https://ffmpeg.org/doxygen/9.0/hxvs_8c_source.html)
(Zhao Zhili, 2025; sourcing rung 1), with the original source identifying
VLC's HX demuxer and ipcam26Xconvert as references. No vendor specification or
recorder-compatible writer is established.

All numeric fields are unsigned little-endian 32-bit integers. Tags are ASCII.

| Record | Offset 0 | Offset 4 | Offset 8 | Offset 12 | Following bytes |
|---|---|---|---|---|---|
| File | HXVS (AVC) or HXVT (HEVC) | width | height | reserved | records |
| Video | HXVF | payload length | PTS in ms | flags (1 = key) | Annex B NAL/slice |
| Audio | HXAF | payload length | PTS in ms | flags | four framing bytes then G.711 A-law |
| Index | HXFI | length field | duration in ms | flags | 200000-byte RAP table |

The audio framing bytes count toward the recorded payload length but are not
coded audio. A-law is mono at 8000 Hz, eight bits/sample; audio packets are
independently decodable. Video and audio use a 1/1000 time base; no separate
DTS or frame rate is stated. Do not invent either. Video dimensions come
from the file header. Audio is exposed only when audio records exist.
Video records with the same timestamp are parts of an access unit: the
container exposes physical records through ReadRecords, and coalesces
consecutive same-PTS video records into a single packet (including across
intervening audio records), preserving the first record's position relative
to audio and all coded bytes. Fragment offsets identify the original pieces.

The optional terminal HXFI table has 25000 pairs (absolute file offset,
relative millisecond timestamp), ending at the first zero offset. Its time
origin is the timestamp at the first indexed HXVF. Equal-time entries are
deduplicated to the first (parameter sets may precede the slice). Validate
offsets and record bounds before using any entry; reject a malformed index as
a whole and fall back to scanning for key flags. Expose a seek point at or
before the requested timestamp and packet iteration from that point.
The index is not media. Its duration is exposed only for a valid table.

Given either file tag and valid records, when opened, then the correct
codec, dimensions, timestamps, key flags, audio and payloads are exposed.
Given a valid terminal index, when seeking, then the first indexed record
of the governing random-access point is returned. Given corrupted bytes or
a truncated/oversized record, when walking, then search forward for a
complete plausible video/audio record without trusting its size for an
allocation. Stop at HXFI or end of data. A damaged payload whose framing
remains intact cannot be distinguished from intact payload; it is passed
through. Reserved/unknown fields are not interpreted. Given an unrelated
file renamed .264/.265, signature probing must not identify HXVS.

Read-only is deliberate per issue #1439: no muxer, recorder index generation,
or claim of output interoperability. No vendor-specific variants beyond the
documented layout are claimed. FFmpeg's full codec parser can split or combine
NAL records differently when malformed or unusual timestamps are present;
comparison with genuine recordings is still required.

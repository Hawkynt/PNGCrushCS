# IFV CCTV DVR reader specification

Source: [FFmpeg ifv.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/ifv.c), blob f0263ed3b448eb89cddea4142cb149ed03aafe28, copyright 2019 Swaraj Hota, LGPL-2.1-or-later (sourcing rung 1). No normative vendor specification is known.

All integer fields below are unsigned little-endian. The file begins with
`11 D2 D3 AB BA A9 CF 11 8E E6 00 C0 0C 20 53 65 44` (including the discriminator following the GUID).
The initial header fields are:

| Offset | Size | Meaning |
|---|---:|---|
| 0x34 | 4 | Creation time, Unix seconds UTC |
| 0x5c | 2 | Width |
| 0x5e | 2 | Height |
| 0x68 | 4 | Video FourCC, known H264 |
| 0x98 | 4 | Audio sample rate |
| 0x9c | 4 | GRAW: mono signed 16-bit LE PCM; PCMU: no audio in the reference reader |
| 0xe4 | 4 | Initial video entry count |
| 0xe8 | 4 | Initial audio entry count |

Video index starts at 0xf8, audio index at 0x14918 when present.
Video entries are 28 bytes, audio entries 24 bytes. Each has absolute
payload offset at +0, byte count at +4, millisecond PTS at +16.
Other fields are not interpreted by the reference reader. The payload is
not prefixed with a known IFV-specific frame marker. Subsequent index
groups follow the last selected packet's end: skip 28 bytes, read video
and audio counts, skip 12 bytes, then read video entries followed by audio
entries. The group header is 48 bytes. Zero counts terminate the walk.
Both streams use time base 1/1000; merge by PTS, video first on ties.
DTS and nominal frame rate are not independently stated. For H264,
Annex B IDR NAL units indicate random access; audio packets are independent.
Unknown video/audio tags are exposed as opaque codec tags (PCMU is the
documented exception); unknown audio with no entries is absent.

Given a valid file, walking packets returns indexed byte slices without
copying them, including audio and video in timestamp order. Given a stream
filter or a requested keyframe at or before a timestamp, the indexed walk
must preserve the payload and timestamps. Given damaged entries (zero size,
offset into index/header, or out-of-file range), skip the entries without
allocating from their declared size; continue with later valid entries.
Given truncated index tables or an impossible continuation, refuse with
InvalidDataException rather than guessing offsets. A damaged payload can
be located by its surviving index but cannot be repaired; no reliable
container-level sync marker is known. Unknown metadata remains uninterpreted.

Writing is explicitly unsupported by issue #1441: no known compatible
consumer or documented writer. No muxer or writer oracle is registered.
Real DVR sample comparisons, parser-derived FFmpeg DTS/flags and
continuation layouts need external verification.

# HXVS / HXVT IP camera recording

The container layout derives from FFmpeg's LGPL-2.1-or-later
[libavformat/hxvs.c](https://ffmpeg.org/doxygen/9.0/hxvs_8c_source.html)
(Zhao Zhili, 2025; sourcing rung 1), with the original source identifying
VLC's HX demuxer and ipcam26Xconvert as references. Both demuxers verify
the authoring profiles below. Native recorder acceptance remains open.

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
table length, offsets, relative timestamps and record bounds before using any entry; reject a malformed index as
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

Issue #1439 tracks the current reader. FFmpeg's full codec parser can split or combine NAL records when malformed or unusual timestamps are present. Compare physical and logical packet boundaries independently.

## Real recording and oracle

The issue's generic camera-dvr index does not identify a HXVS sample. FFmpeg's
[demuxer submission](https://www.mail-archive.com/ffmpeg-devel@ffmpeg.org/msg185622.html)
identifies the real FATE recording [A231130_171422_171436.265](https://github.com/francescovannini/ipcam26Xconvert/blob/main/test_videos/A231130_171422_171436.265)
(MD5 `699c55abdde89766a046c9b0f2555024`), also stored as
`hxvs/A231130_171422_171436.bin` in the FATE sample suite. It has 187 HXVF
records, 696 HXAF records, 175 grouped video access units, 2560×1920 HEVC,
mono 8000 Hz A-law, and a 13920 ms HXFI duration with four distinct seek points.

An independent byte-level inspection of the original sample agrees with all 36
video and 150 audio packet vectors in FFmpeg's published
[framecrc reference](https://github.com/FFmpeg/FFmpeg/blob/master/tests/ref/fate/hxvs-demux)
(first three seconds): relative PTS, payload length, Adler-32 (seed zero), and
key flags. The managed reader preserves absolute timestamps and physical order;
FFmpeg's parser and framecrc muxer rebase and reorder packets and synthesize DTS.
The regression test compares each stream separately; supply the original file
via `HXVS_FATE_SAMPLE` to execute the test. The actual recording is not vendored.
The C# test and real video decode still require execution.


## Authoring AVC and HEVC recordings

Write `HXVS` for AVC or `HXVT` for HEVC, the visible width and height,
and the reserved u32 copied from the original profile. Both tested
fresh combinations write zero. Use one `HXVF` per complete Annex B
NAL unit. Its length includes the start code. Give each fragment of
an access unit the same millisecond timestamp and keep fragments in
original coded order. Include parameter sets before the first picture
that depends on them and before an indexed closed random-access picture.
A video flag of 1 marks a random-access record. The original HXVT
capture uses 1 for the indexed VPS, SPS, PPS and slice records, and 2
for the checked predicted picture. Both authoring profiles use those
values. Preserve other flags on a structural rewrite.

For A-law, store `00 01 50 00` before the coded bytes and count all
four prefix bytes in the record length. This prefix and flags zero
occur in the checked native audio records. Each native record contains
160 bytes of A-law after the prefix, representing 20 ms at 8 kHz.
Preserve physical record order, even when audio timestamps precede an
adjacent video timestamp. On a new file, set PTS independently from
the video cadence and cumulative audio sample count. With no audio,
write only video records. The managed reader exposes no audio stream
in that profile. FFmpeg 9.1 declares an empty audio stream.

For a seek table, append `HXFI`, little-endian u32 200000, the duration
in milliseconds, and the original index flags. The checked original
and the indexed vectors use flags `0000F27C`. Copy existing flags on
remux. Allocate exactly 200,000 bytes for pairs. Each pair is the
absolute offset of a random-access `HXVF` and the timestamp minus the
first indexed video timestamp, both little-endian u32. Use increasing
offsets and nondecreasing relative timestamps. The checked capture
repeats the relative timestamp for every random-access fragment.
The first pair at a given timestamp has to include the parameter sets
needed to decode that picture. Fill unused pairs with zeros. Omit the
whole `HXFI` record for the index-free profile. A writer must stay
within the u32 field ranges and the 25,000-pair table capacity.

The native HEVC seek table has 16 populated entries at four distinct
seek times. All sixteen offsets and timestamps match their `HXVF`
headers. The first four offsets are 16, 60, 125 and 152, all at the
first picture's timestamp 562897561 ms. The next group times relative
to it are 160, 480 and 9120 ms. The stored duration is 13920 ms and all
unused table bytes are zero. [Original FATE sample](https://fate-suite.ffmpeg.org/hxvs/A231130_171422_171436.bin).

## Authoring verification

- Eight files combine AVC and HEVC with audio present or absent and
  the seek table present or absent. Each file has eight original
  generated pictures at 128 × 96 and 25 fps. Use random-access
  pictures at ordinals zero and four. Set the first video time to
  562897561 ms, and add 40 ms per picture. When audio is present, emit
  sixteen 160-byte A-law records with 20 ms spacing. Place the two
  corresponding audio records after the first video fragment for
  each picture. The indexed files use duration 320 ms.
- FFmpeg 9.1 yields the original payload hashes and exact decoded
  picture hashes in all eight files. The indexed audio variants seek
  to the second keyframe at the exact absolute byte offset. FFmpeg
  also reports a terminal demux error after delivering the last
  picture on the four indexed files when invoked with `-xerror`.
  The index-free files finish cleanly in that mode.
- The managed reader matches all 180 physical records, all grouped
  video units and their fragment offsets, and the two seek positions
  with and without `HXFI`. It reports a 320 ms duration only when the
  index is present. Fresh recordings on physical hardware and the
  wider meanings of the reserved and index flag fields remain open.

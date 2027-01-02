# IFV CCTV DVR container

The checked profiles carry indexed Annex B H.264 and optional mono PCM.
The current implementation is a reader for issue #1441. The source reference is
[FFmpeg ifv.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/ifv.c),
blob `f0263ed3b448eb89cddea4142cb149ed03aafe28`, copyright 2019 Swaraj Hota,
LGPL-2.1-or-later (sourcing rung 1). The five
[FFmpeg ticket 2956 recordings](https://samples.ffmpeg.org/ffmpeg-bugs/trac/ticket2956/)
supply the field values and framing below. The
[Vacron VDH-1648 manual](https://www.vacron.com/download/manual/DVR/EN-VDH-1648-MANUAL-V1.0.pdf#page=48)
describes the recorder's IFV export and its separate DVRPlayer utility.

## File header

Integers use little-endian byte order. The first 200 bytes consist of four
consecutive descriptors, followed by the first 48-byte group header. Their
16-byte identifiers are written in the byte order shown below. In each
descriptor the unsigned word immediately after the identifier is its byte
length, including the identifier and length word.

| Offset | Length | Identifier in file order | Role |
| --- | ---: | --- | --- |
| `00` | 68 | `11 D2 D3 AB BA A9 CF 11 8E E6 00 C0 0C 20 53 65` | File identity and timestamps. The first 17 bytes, ending in `44`, are the probe signature. |
| `44` | 56 | `41 52 D1 86 1D 31 D0 11 A3 A4 00 A0 C9 03 48 F6` | Coded video descriptor. |
| `7C` | 48 | `E3 CB 1A 4B 0B 10 D0 11 A3 9B 00 A0 C9 03 48 F6` | Audio descriptor, also present in the recordings without audio. |
| `AC` | 28 | `20 DB FE 4C F6 75 CF 11 9C 0F 00 A0 C9 03 49 CB` | Metadata descriptor. The words at `C0` and `C4` are carried through opaque. |
| `C8` | 48 | `74 D4 06 18 DF CA 09 45 A4 BA 9A AB CB 96 AA E8` | First group header. |

| Offset | Width | Field |
| --- | ---: | --- |
| `14` | 32 | Zero-padded ASCII format comment. Observed `This is h.264 file ver 1`, `This is h.264 file ver 2` and `This is DVR record file ver 2`. |
| `34` | 4 | Creation time in Unix seconds UTC. The video clock can start earlier than this field. |
| `38` | 4 | Recorder end-time field in Unix seconds. Some archived exports retain times outside the visible packet interval. Preserve this distinction in a remux. |
| `3C` | 4 | Declared file extent. It equals the actual length in two finished archives and can be stale in truncated or unfinalized files. Use the actual finished length in fresh files. |
| `40` | 4 | Observed 1 with video only and `0x101` with PCM. Other bits have not been established. |
| `58`, `90` | 4 each | Value 1,000 in all five samples, consistent with the indexed clock. |
| `5C`, `5E` | 2 each | Width and height. Observed 352 × 288, 960 × 576 and 1920 × 1080. |
| `60` | 4 | Binary32 nominal frame rate. Values 25.0 and 30.0 occur. Use index timestamps for actual packet cadence. |
| `68` | 4 | Video FourCC `H264`. |
| `94`, `96` | 2 each | Audio channels and bits per sample. Mono 16-bit in both GRAW files. The unused PCMU descriptors contain 8 or 16 bits. |
| `98` | 4 | Audio sample rate, 8,000 in the archive. |
| `9C` | 4 | `GRAW` for signed 16-bit LE PCM. `PCMU` accompanies zero audio entries in all three checked files. The managed and FFmpeg readers expose no audio stream in that profile. |
| `A0`, `A4` | 4 each | Both GRAW originals carry 642 and 40, matching their audio packet length and approximate millisecond cadence. Unused PCMU values vary. |

Keep uninterpreted descriptor values from the same donor or chosen profile.
A video-only file can use the checked PCMU descriptor with empty audio
tables. This profile does not establish a coded μ-law track.

## Group headers and indexes

A group's fixed header is 48 bytes and starts with the group identifier.
Offsets in this table are relative to that header, even in continuation
groups.

| Offset | Width | Field |
| --- | ---: | --- |
| `00` | 16 | Group identifier from the file header table. |
| `10` | 4 | Total group bytes from its identifier to the byte after the final payload, including header and reserved tables. |
| `14`, `18` | 4 each | First and last indexed millisecond PTS over both streams. |
| `1C`, `20` | 4 each | Used video and audio index entries. |
| `24`, `28` | 4 each | Reserved video and audio slot counts. All native samples observed reserve 3,000 video slots and either 4,000 audio slots or zero. |
| `2C` | 4 | Zero in the checked groups. |

The initial video table begins at `0xF8`. Video entries are 28 bytes. The
reserved video slots extend to `0x14918`, where the first audio table
starts when audio is enabled. Its entries are 24 bytes. Reserved audio
slots extend to `0x2C018` in the checked GRAW layout. The first payload is
at `0x14918` without audio or `0x2C018` with it, even when the file has
only a few records. Zero-fill unused initial slots for fresh files. Copy
them as opaque bytes for an exact structural replay.

For continuations, the video table starts immediately after the group
header. All captured continuation groups have video used count equal to its
capacity. The existing readers compute the audio start using the video used
count. For a fresh indexed continuation keep video capacity equal to video
count so the audio table follows the live video entries. The original PCM
continuation reserves 4,000 audio slots and uses 2,991. Padding after its
live audio entries is safe because the payload offsets are absolute.
Compact continuation capacities also read correctly in both readers.

Each entry uses this common layout.

| Offset | Width | Field |
| --- | ---: | --- |
| `00` | 4 | Absolute payload offset. |
| `04` | 4 | Payload byte count. |
| `08` | 8 | Video capture time in Unix microseconds. All checked audio entries have zero. The video capture time and relative PTS may differ by sub-millisecond rounding and recorder-clock adjustments. |
| `10` | 4 | Presentation time in milliseconds relative to the recording's timeline. |
| `14` | 4 | Video flags. Four originals use 3 at observed IDR positions and 0 for predicted pictures. The 960 × 576 version-2 file uses 5 and 1. The index word is zero in checked audio entries. |
| `18` | 4 | Video-only trailer word, zero in every checked entry. |

The first picture in each of five archives has SPS, PPS, SEI and IDR NAL
units, with index flag 3 or 5. The next two entries in each archive have
non-IDR picture NALs and flag 0 or 1. Preserve the selected flags and the
matching native metadata when repacking. For the checked 3/0 H.264 flag profile,
write 3 for IDR and 0 otherwise. Existing readers derive keyframe status
independently from the coded pictures.

## Authoring

- Supply one H.264 stream as complete Annex B access units. Put the required
  parameter sets in band at the start and at independently seekable entry
  points. For the checked audio profile, interleave signed 16-bit LE 8 kHz
  mono PCM packets. The archived PCM sizes are 642 bytes, which a raw PCM
  decoder treats as 321 signed samples. No separate PCM subheader was
  established.
- Within each stream, order entries by presentation timestamp. Write raw
  packet bodies contiguously in merged timestamp order, taking video first
  on ties. The last indexed packet should end at the next group identifier
  or at EOF. Use 32-bit checked lengths, counts, offsets and timestamps.
- Populate the group header and its reserved tables, then append the packet
  bodies in the recorded order. For every entry, calculate the absolute
  offset from the whole file start. Group offsets do not need alignment.
  The first group's total byte count begins at `0xC8`, rather than the
  beginning of the file. Close the recording after the payload of the final
  indexed packet. The two complete short archival files require no final
  zero-count group. Readers can use zero counts to stop a group walk.
- Retain the source's physical ordering and raw descriptors for lossless
  remux. Recalculate counts, offsets, lengths and affected bounds when
  reauthoring. Keep recorder-specific unknown fields from the chosen
  native profile. The semantics of opaque metadata, native seek policy and
  additional audio and video subtype identifiers remain open.

## Verification

The metadata analysis covers 33,566 video entries and 6,546 audio entries
in 12 groups from five archived recordings. Payload offsets are contiguous
within each of these groups, with equal physical and timestamp-selected end
positions. The archived file `1111.ifv.ifv` references 256 packets beyond
EOF in its final inspected group. Its declared extent also exceeds its
physical length. Three video packet prefixes per file establish the
sampled NAL and flag combinations.

Four independently authored recordings use the original 200-byte
descriptor sets from `1111.ifv.ifv` (video only) and `7.ifv` (GRAW) as
templates. Replace creation and end times with 1,712,345,000, file extent
with the output length, and use 352 × 288 at nominal 25 fps. The eight video
access units are FFmpeg libx264 output from
`testsrc2=size=352x288:rate=25`, with `-preset ultrafast -threads 1` and
`-x264-params keyint=4:min-keyint=4:scenecut=0:bframes=0:repeat-headers=1:aud=1`.
Video PTS starts at 0 in steps of 40 ms, with IDRs at 0 and 160. For PCM,
write packet n at video PTS + 10 ms and fill its 321 signed samples from
`((sampleIndex + 53*n) * 101) mod 4096 - 2048`.

| Fixture | Groups | Size | Expected events |
| --- | --- | ---: | --- |
| Video only | 8 video | 128,959 bytes | Eight video packets. |
| Video plus PCM | 8 video and 8 audio | 230,095 bytes | Sixteen packets. |
| Video continuation | 4 + 4 video | 129,119 bytes | Eight video packets. |
| PCM continuation | 4 video and 4 audio in each group | 230,351 bytes | Sixteen packets. |

The managed reader verifies packet hashes, timestamps, both stream
descriptors, creation time, both IDRs and seeking from 165 ms back to the
160 ms IDR. FFmpeg n9.1 verifies every real packet hash and timestamp and all
eight decoded picture hashes per file. FFmpeg additionally emits an empty
no-PTS video packet at a continuation boundary. The managed reader omits
that packet.

A fifth fixture with 3,000 reserved video slots and only four used slots
in the second group misplaces the audio table for both existing readers.
FFmpeg drops the intended second-group audio. The managed reader eventually
fails when continuing from the last selected video packet into data it
expects to be a group header. The checked compact continuation layout avoids
this incompatibility.

The publicly listed Vacron H.264 and HD Player packages target `.264`
and `.nvr` inputs. Those packages do not establish native IFV acceptance.
A matching IFV DVRPlayer installation or actual DVR acceptance remains
unverified.

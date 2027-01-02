# LVF (LVFF) container

## Evidence and scope

The wire layout below is derived from [FFmpeg's LVF demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/lvfdec.c) (LGPL-2.1-or-later, copyright 2012 Paul B Mahol; source blob daa9bd03226a3ed8c55d86d4547f408e2ad666a4). The public corpus contains [test.lvf](https://samples.ffmpeg.org/camera-dvr/test.lvf), described as an H.264 DVR recording. No published wire specification or native index layout was found. Issue #1453 registered the LVF reader. The verified authoring layouts are specified below.

## Wire layout

All integers are unsigned little-endian. FourCCs are stored in byte order.

- File signature: LVFF at byte 0; stream count (u32) at byte 16. Probe requires 1–256; only one video or one video and one audio stream are documented (counts above two are refused by name).
- Stream descriptors start at byte 1032. Each has a four-byte ID and u32 body size, followed immediately by that many bytes (no alignment). They must fit before the packet area at byte 2056. ID zero terminates descriptors.
- 00fm (video, minimum 20 bytes): width and height u32 at body offsets 4 and 8; AVI/BMP codec FourCC at 16. 01fm (audio, minimum 15 bytes): WAVE codec tag u16 at 0, channels u16 at 2, sample rate u16 at 4, bits per coded sample u8 at 14. Reserved bytes and descriptor extensions have no known meaning. The declared descriptors must be unique, in video then optional audio order; unknown descriptors are refused.
- Packets start at byte 2056 (2048 + 8). Chunk prefix: ID (4 bytes), body size (u32). IDs 00dc and 01wb address video and audio respectively. Body begins with u32 timestamp in milliseconds, u32 flags (bit 12 = key frame), then the opaque coded payload; body size includes these eight bytes. No separate DTS, duration or frame rate is stated by the known layout. Raw timestamps are exposed without guessing decode order or wrap epochs. Size 0xffffffff is end of stream.
- Known stream and packet fields are promoted into the shared video model; raw codec tags remain unchanged (including numeric WAVE tags and unknown FourCCs). No decoding, packet rewriting or implied frame timing in the demuxer.
- No on-disk index is documented; sequential packet walking and the common viewer's keyframe-based seeking are available. At a valid boundary, skip bounded printable non-packet chunks by their size; when a header is malformed or zeroed, search bytewise for the next complete known packet with a declared stream and in-bounds size. Recovery is best effort: payload may contain a false marker and a plausible corrupted size cannot always be detected. Do not recover across the explicit end marker. A truncated final packet is not emitted; malformed file/descriptor headers are rejected before enumeration. No packet-sized allocation from untrusted sizes.

## Observable behaviour

- Given a valid video-only or video/audio LVFF recording, when opened, then the registry detects LVF, returns declared geometry and tags, and enumerates opaque payloads in storage order with exact PTS and key flags. Filtering one stream preserves order.
- Given an unknown codec, when demuxed, then the raw tag and bytes survive; only decoding may refuse it.
- Given malformed magic/count/descriptor length or an unsupported stream layout, when opened, then it is rejected explicitly. Renaming arbitrary bytes to .lvf does not establish a signature.
- Given a damaged recording with a zeroed block between intact packets, when walked, then the next bounded complete known packet is recovered; an incomplete tail is never delivered as a full packet.

## Validation

Synthetic wire-level tests cover framing, timestamps, flags, descriptors and damage. An opt-in real corpus comparison uses ffprobe with generic parsing/fill-in disabled to compare demuxer packets, not codec-level inferred timing. Set LVF_SAMPLES to a directory of .lvf recordings. The verification below includes 65 real video packets and fresh video/audio files.

## Authoring

The checked profiles use one video stream and optionally one audio stream.
The original file has a 2,056-byte header block, beginning with `LVFF`.
Preserve this block as a template for an exact remux, updating the stream
count and descriptors only when the stream configuration changes. The
first descriptor and the first packet always begin at `0x408` and
`0x808` respectively in the checked layouts.

### File header and descriptors

The 2011 [test.lvf recording](https://samples.ffmpeg.org/camera-dvr/test.lvf)
carries one `x264` video stream. The prefix fields below are observations. Carry the uninterpreted words through
a structural rewrite.

| File offset | Width | Observed value |
| --- | ---: | --- |
| `00` | 4 | ASCII `LVFF`. |
| `04`–`0C` | 3 × u32 | `0x1C`, `0x10000`, 0. |
| `10` | u32 | Stream count 1. Set 2 when writing an audio descriptor and audio stream. |
| `14` | u32 | 1. |
| `38`, `3C` | u32 each | 25 and 1. The archived packet cadence varies, so these words do not set per-picture timing. |
| `40` | u32 | `0x4D72C240`. The two readers ignore it. Its interpretation has yet to be verified against a native tool. |
| `50` | 17 bytes | ASCII `lvf video stream.` followed by zero padding. |
| `E0`–`EC` | 4 × u32 | `0x15F3D`, 1, `0x10D19234`, `0x8C88`. |

For new video-only files intended for the two verified readers, either
retain the archived pre-descriptor region or zero-fill it except for
`LVFF` and the stream count. Native hardware acceptance of the
minimal header needs a native verification.

Write each descriptor as an ASCII four-byte ID and a u32 body length,
then the body. For `00fm`, a 40-byte bitmap-style body reproduces the
archived shape. Write its body length value 40 at body offset 0, the
positive width and height at offsets 4 and 8, `00 00 0C 00` at offset
12 and `x264` at 16. The remaining bytes in the original descriptor
are zero. A 20-byte minimum descriptor with `H264` at offset 16 also
works in both readers. Both tags carry complete Annex B H.264
access units. Keep SPS/PPS in-band with the stream and at independently
seekable entry points.

To add audio, follow `00fm` with `01fm`. The 18-byte WAVEFORMATEX-style
descriptor below is verified with signed 16-bit PCM, A-law and μ-law.
All populated words are little-endian.

| Audio body offset | Width | Field |
| --- | ---: | --- |
| `00` | u16 | Numeric WAVE format tag, 1 for signed 16-bit PCM, 6 for A-law and 7 for μ-law. |
| `02` | u16 | Channel count. |
| `04` | u32 | Sample rate. Use an upper word of zero because both readers take the low u16. |
| `08` | u32 | Bytes per second, sample rate times block alignment. |
| `0C` | u16 | Block alignment, channels times coded bytes per sample. |
| `0E` | u16 | Bits per coded sample. Both readers take the low byte. |
| `10` | u16 | Zero extra bytes in this profile. |

The min-size supported audio descriptor is 15 bytes. For freshly authored
files use the full 18-byte structure above. The implementation and FFmpeg
expose the audio stream when it is declared. The FFmpeg n9.1 tag-1 mapping
interprets an authored 8-bit PCM descriptor as signed 16-bit PCM. The
byte payload and timestamps still demux intact. Use signed 16-bit PCM under tag 1 for FFmpeg-compatible PCM decoding.

After the final descriptor write a zero ID and size and pad with zero bytes
through `0x807`. There is no alignment padding between descriptors or media
chunks. Preserve opaque descriptor extensions in a structural remux.

### Packets, timestamps and termination

For each coded packet write `00dc` or `01wb`, the little-endian u32
value `8 + payload size`, a u32 millisecond PTS, a u32 flags word and
the input payload. Store audio bytes directly in their encoded WAVE
format with no WAVE file header. Retain the source's physical ordering
for opaque remuxes. For new interleaving write in coded video order
while selecting the audio chunks by time. Do not assign a decode time
or duration in the container.

The original 65-packet prefix has flags `0x00191142` on packets 0, 20,
40 and 60, and `0x00192142` on the other 61. The former have the
`0x1000` key bit set. Use these two observed flag words for the checked
native-style profile. For a minimal profile, bit `0x1000` is the only
reader-visible flag. For the verified fresh audio vectors it is set
on every independently decodable audio chunk. Other native flags and
channel metadata remain opaque.

Store the low 32 bits of the millisecond clock. The managed reader
exposes the raw unsigned value. FFmpeg can unwrap around the initial
origin and report negative timestamps before rollover, even with raw
packet parsing selected. Compare timestamps modulo `2^32` when
preserving the raw clock.

A fresh file can end immediately after the final payload, or write
an eight-byte terminal chunk consisting of `00dc` and a size of
`0xFFFFFFFF`. A bounded printable opaque chunk such as `JUNK` is
skipped by both readers. Keep it byte-exact and at its recorded
position for a remux. Place the terminal at physical EOF. Raw
demuxing and the managed reader stop at the sentinel if bytes follow.
The default FFmpeg decoding path can look past the sentinel and
attempt to parse a following video-like chunk. The verified profile
does not require a separate index.

## Authoring verification

The first 65 records of the archived 352 × 240 H.264 file were read
and checked by both implementations. The verified prefix is 1,539,023
bytes, SHA-256 `aa5edd1788defabb656075de144cb87071e31e2ad6ea4814eae8003f573a0483`.
Both readers agree on all packet lengths, timestamps, hashes, key
flags and geometry. The first timestamp is `0x8846CB75`. All 65
records are video, with no gaps or alignment padding. The first
compressed payload is 39,192 bytes.

The fresh vectors use eight 352 × 240 pictures from
`testsrc2=size=352x240:rate=25`, encoded with FFmpeg libx264,
`-preset ultrafast -threads 1` and
`keyint=4:min-keyint=4:scenecut=0:bframes=0:repeat-headers=1:aud=1`.
The two keyframes occur at 0 and 160 ms in the zero-origin vectors.
Both readers match all packet bytes, tags and key flags. FFmpeg
decodes the same eight picture hashes as the raw H.264 stream.
The first decoded frame MD5 is `ecb27c0345ebae63eae3d0eafdd54924`.

| Fixture | Expected result |
| --- | --- |
| Native-shaped, video only | Eight video packets with the 40-byte `x264` descriptor and terminal. |
| Video-only physical EOF | Eight video packets with the same descriptor and no terminal. |
| Minimal header | Eight video packets with a 20-byte `H264` descriptor. |
| Opaque chunk | An odd-length `JUNK` body between video chunks does not affect the eight video packets. A separate trailing-data variant exposes the strict FFmpeg decoding difference described above. |
| Stereo PCM | Eight video and eight audio chunks, tag 1, 16,000 Hz, two channels, 16 bits. FFmpeg decodes all 10,240 signed channel samples exactly. |
| Mono A-law | Eight video and eight audio chunks, tag 6, 8,000 Hz, one channel, 8 bits. FFmpeg agrees with all 2,560 independently expanded samples. |
| Mono μ-law | Eight video and eight audio chunks, tag 7, 8,000 Hz, one channel, 8 bits. FFmpeg agrees with all 2,560 independently expanded samples. |
| Clock rollover | A video start of `0xFFFFFF84` and 40 ms steps wraps after the fourth picture. FFmpeg reports the first and fourth video timestamps as −124 and −4. The managed reader exposes the encoded bits. The audio track exercises opaque 8-bit tag-1 packets and the decoder compatibility limit above. |

The [Zmodo software guide](https://kb.zmodo.com/index.php?solution_id=1028)
identifies a legacy LVF-to-AVI tool for its 8100 and 8110 DVRs. Its download
was unavailable for these checks. Native Zmodo acceptance, the full
recorder metadata mapping and additional source dialects remain open.

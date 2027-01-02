# IndigoVision 8000 (IV8) recording

IV8 stores MPEG-4 Part 2 Visual in length-prefixed records. The verified
authoring profile covers a single video stream with ordinary and reordered
pictures. The current registry exposes the reader described in issue #1443.

The transport reference is FFmpeg's [iv8.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/iv8.c)
(LGPL-2.1-or-later, copyright 2009 Michael Niedermayer; consulted source blob
`635675cdc7ee8c0c57fcae2aafb779e5b8cc3789`). The
[FATE packet reference](https://github.com/FFmpeg/FFmpeg/blob/master/tests/ref/fate/iv8-demux)
uses [zzz-partial.mpg](https://fate-suite.ffmpeg.org/iv8/zzz-partial.mpg).
The [full camera recording](https://samples.ffmpeg.org/camera-dvr/zzz.mpg)
is listed in the same archive. The fixed video header matches
[RFC 3550 §5.1](https://www.rfc-editor.org/rfc/rfc3550.html#section-5.1) and the
MPEG-4 Visual payload rules in
[RFC 6416 §5.1](https://www.rfc-editor.org/rfc/rfc6416.html#section-5.1).

## Wire layout

The first byte starts a record. Records follow consecutively with no alignment
or intervening padding. The first four bytes are the IV8 prefix. The following
12 bytes are the fixed RTP header in video records. Multibyte fields are
big-endian.

| Offset | Width | Meaning |
| --- | --- | --- |
| 0 | 2 | Record kind. `0x0101` is video. Both readers skip `0x0102`. |
| 2 | 2 | Unsigned byte count starting at offset 4, including the 12-byte fixed header. Legal framing lengths are 13 through 65,535. |
| 4 | 1 | `0x80` for video. This sets RTP version 2 with zero CSRC entries and clears the extension and padding bits. |
| 5 | 1 | `0x60` on a continuing fragment, `0xE0` on the last or only fragment of a picture. The low seven bits are payload type 96. |
| 6 | 2 | Unsigned video record sequence. Increment by one per video record modulo 65,536. |
| 8 | 4 | RTP presentation timestamp at 90,000 ticks/second. Store the low 32 bits and repeat them on every fragment of the picture. |
| 12 | 4 | RTP synchronization source identifier (SSRC). Keep it constant for the stream. |
| 16 | variable | Exactly `length - 12` consecutive MPEG-4 Visual bytes for a video record. |

The archive opens with the following 16 bytes. The first fragment carries
940 bytes at timestamp 847,765,931 and sequence 63,959.

```text
01 01 03 B8 80 60 F9 D7 32 87 E1 AB 6A 13 E3 88
```

The first 100 archived fixed headers have contiguous offsets and sequence
values through 64,058, and all carry SSRC `0x6A13E388`. The first four pictures
have 22 fragments each: 940 bytes, twenty 992-byte fragments and respective
remainders of 103, 102, 114 and 111 bytes. They total 20,883, 20,882, 20,894 and
20,891 bytes, matching the first four FATE packet sizes. The next 12 headers
start a fifth picture and have the same initial fragment sizes. Every observed
picture uses one timestamp across its fragments, with 3,600 ticks between
pictures. FFmpeg reports 704 × 576 for this sample. Geometry and cadence come
from the actual pictures and their timing.

## Authoring one video stream

1. Accept MPEG-4 Visual access units in coded order with presentation times.
   Keep the initial visual-object and layer configuration in-band with the
   first picture. Preserve in-band configuration changes and user data as
   part of their access units. Keyframe status comes from the VOP coding type.
2. Rescale presentation times to the 90 kHz clock and add the selected RTP
   origin. At 25 pictures/s the usual presentation interval is 3,600 ticks.
   Keep coded order when B-pictures make the presentation timestamps
   nonmonotonic. Select an initial sequence and SSRC for a fresh recording,
   or preserve the original values and wrap behavior for a packet-for-packet
   rewrite.
3. For the observed fragmentation profile, write up to 940 payload bytes
   first and up to 992 in each following fragment of the same access unit.
   Set the marker only on its final fragment. The byte stream is copied in
   order, with no additional fragmentation header. Framing permits other
   payload sizes from 1 through 65,523 bytes. A given split can be retained
   if its offsets start at zero and partition the access unit into nonempty
   payloads within that range.
4. For automatic detection by the existing readers the opening record must
   contain exactly 940 bytes and continue into a second record. Both readers
   explicitly open valid short, single-record or differently fragmented
   openings without this probe match. If the opening unit has at most 940
   bytes, use explicit format selection. Finish the file immediately after
   the final marked record.

To extend a wrapping clock, unwrap the unsigned 32-bit samples in the
timeline while retaining the original bits for a lossless remux. Both existing
readers expose a signed 32-bit interpretation without extension. Crossing
`0x7FFFFFFF` therefore jumps backward in their timestamp output. Prefer a
nonnegative origin with sufficient room below that boundary when compatible
with the intended recording length.

An opaque structural rewrite can copy an existing type `0x0102` record with
its complete bytes and original relative position. Its payload semantics and
any dependence on video edits remain unknown. Both readers ignore its contents
and marker. Omit these records when creating a fresh video-only file. The
verified profile has no fields for audio tracks, wall-clock capture time,
container tags, DTS, duration, an index or multiple RTP sources. A demuxer can
derive timing or indexing from the coded stream at runtime. Native player
acceptance, true `0x0102` records and wider recorder profiles require an
identified legacy recording or exporter.

## Reader behavior

- Given the known six-byte probe signature (`01 01 03 B8 80 60`), detect IV8
  irrespective of extension. Given unrelated bytes, the extension alone does
  not identify the format. Explicit managed opening accepts a structurally
  valid first video record at any permitted length.
- Given consecutive fragments and intervening type `0x0102` records, emit
  the concatenated video bytes with the first video fragment's PTS. The
  managed reader exposes fragment offsets relative to the concatenated
  packet.
- Given an I-VOP, P-VOP or B-VOP, resolve keyframe status from the elementary
  stream. The managed reader leaves DTS unset.
- Given an invalid record boundary, discard any incomplete picture and scan
  forward for a plausible complete video record with flags `0x8060` or
  `0x80E0` and an MPEG-4 start code at the payload start. This is best-effort
  recovery. Reject unrecoverable malformed boundaries and discard a cut-off
  picture after the last complete one.

## Verification

The native evidence consists of the first 100 fixed headers of the archived
FATE sample. The opt-in existing regression uses the first 23 complete
packets, their sizes, seed-zero Adler-32 values, relative timestamps and
keyframe flags. It requires the complete fixture at `IV8_FATE_SAMPLE`. The
header inspection did not use this full-file test.

Eight authored vectors were checked with FFmpeg n9.1 and the managed reader.
The first six used FFmpeg MPEG-4 Visual from eight frames of
`testsrc2=size=128x96:rate=25`, with `-bf 0 -g 4 -q:v 3 -f m4v`.
All eight access-unit hashes, key flags and timestamps matched. Decoding the
transport yielded the same eight frame hashes as the raw MPEG-4 stream. The
first access unit was 4,667 bytes with SHA-256
`ada7d484555634f25f8ff9885b12fe79664b61a07c02915ed767051e1c98d849`.
Its decoded frame MD5 was `fdafba5f730927c3c95293426f7cde96`.

| Vector | Expected result |
| --- | --- |
| Native-size fragments | 23 video records, initial timestamp 90,000 and sequence 65,532. Sequence wraps at the fifth record. Both readers auto-detect. |
| Skipped records | The same 23 video records plus sixteen `0x0102` records carrying unrelated timestamps and marker bits. Both readers return the original eight pictures. |
| Single-record pictures | Eight marked records, with a 4,667-byte opening payload. Explicit format opening succeeds. |
| Uneven splits | 30 records with a 4-byte opening fragment and 992-byte continuations. Explicit format opening succeeds. |
| Signed boundary | Initial clock `0x7FFFF000`. The first three reported timestamps are 2,147,479,552, 2,147,483,152 and −2,147,480,544. |
| Clock rollover | Initial clock `0xFFFFF000`. The first three reported timestamps are −4,096, −496 and 3,104. |
| Framing limits | One 512 × 384 picture of 168,642 bytes with fragment lengths 940, 1, 65,523, 65,523 and 36,655. Both readers recover the full access unit and FFmpeg returns the same decoded frame as the elementary stream. |
| Reordered pictures | Eight 128 × 96 pictures using `-bf 2 -g 8 -q:v 3` in 21 records. Both readers return timestamps in coded order as 90,000, 100,800, 93,600, 97,200, 111,600, 104,400, 108,000 and 115,200. FFmpeg decodes the same eight presentation-order frames as the elementary stream. |

FFmpeg n9.1 reports `Operation not permitted` at EOF after yielding the
complete final picture, including on the one-picture vector. The reference
reads another header at EOF and returns a generic negative result when its
length is below 13. The managed reader completes normally and both readers
return every expected packet. No terminal record was needed.

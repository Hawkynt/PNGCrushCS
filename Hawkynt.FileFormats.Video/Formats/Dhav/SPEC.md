# Dahua DAV (DHAV) recording

Issue #1432 tracks the demuxer.
Source: [FFmpeg DHAV demuxer](https://ffmpeg.org/doxygen/trunk/dhav_8c_source.html), Paul B Mahol, LGPL-2.1-or-later (sourcing rung 1).
No normative vendor specification or independent writer is known.

## Wire layout

A recording starts with DHAV or a DAHUA 1024-byte preamble. Each record
has a 24-byte header: magic (4), type, subtype, channel, subnumber, LE32
frame number, LE32 total size, LE32 packed calendar, LE16 clock counter,
extension byte count, checksum byte. Extensions precede the opaque payload;
the final eight bytes are dhav and the repeated LE32 total size.
Calendar fields from low to high are seconds (6 bits), minutes (6), hours
(5), day (5), month (4), year since 2000 (6).
Types FD/FC are key/predicted video; F0 is audio; F1 is a non-media record.

Extension types 80 and 81 are four bytes: dimensions in units of eight
at offsets 2/3 and video codec/frame rate at offsets 2/3 respectively.
82 is eight bytes with LE16 pixel dimensions at offsets 4/6.
83 is four bytes with channels, codec, sample rate index at offsets 1/2/3.
8C is eight bytes with the same fields at offsets 2/3/4.
88, 91, 92, 93, 95, 9A, 9B, B3 are eight bytes; 84, 85, 8B, 94, 96,
A0, B2, B4 are four. Unknown extension types terminate interpretation of
the remaining extension bytes, without changing the payload boundary.
Rate indices 0..12 map to 8000,4000,8000,11025,16000,20000,22050,32000,
44100,48000,96000,192000,64000 Hz; other indices use 8000 (FFmpeg fallback).

Video identifiers 01 MPEG-4, 03 MJPEG, 02/04/08 AVC, 0C HEVC.
Audio identifiers 07 signed PCM8, 0C/10 PCM16LE, 0A/16 mu-law,
0E A-law, 1A AAC, 1F MP2, 21 MP3, 0D MS ADPCM.
Unknown identifiers remain opaque and are named numerically.

## Observable behavior

- Given a valid recording, when opened, then streams appear in first
  declaration order (one video and one audio per channel; subnumber is not used as a stream identifier), with declared geometry, codecs and a 1/1000 time base.
- Given consecutive packets of a stream, when walked, then payloads are
  zero-copy slices, FD and F0 are key packets, FC is not. PTS is UTC epoch
  milliseconds at the first packet of each calendar second, then advances
  by the clock counter difference (negative difference adds 65535, as in
  FFmpeg); repeated counters use the frame-number delta and declared FPS.
  DTS is unstated; packet duration is the oracle's one tick.
- Given a damaged length/footer, when scanning, then resume at the next
  structurally valid record. Incomplete final records are not yielded.
  No allocation is based on a claimed record length. Unknown record types
  are refused by name rather than silently treated as video.
- Given arbitrary bytes with a .dav extension, signature detection does
  not accept them solely because of the name.

## Writing the FFmpeg-compatible MJPEG and PCM profile

Emit complete records in input order. Field endian, length and calendar
packing follow the table above. The total record length is 24 plus the
extension length, packet payload length and eight footer bytes. Put the
same length in the footer. There is no alignment padding. Use an `FD`
record for each independently decodable JPEG and `F0` for PCM audio.
The video extension contains `81 00 03 19` for MJPEG at 25 frames/s plus
one geometry extension. PCM16LE uses codec 0C and, at 8 kHz, rate index
2. Use a single logical source channel with subtype and subnumber zero
for this profile. A writer can emit the test profile with or without the
1,024-byte prefix. Retain the supplied prefix and all uninterpreted
record fields on a structured remux. A newly authored FFmpeg-compatible
record can set the checksum byte to zero for the two historical vectors
below. Use the native header sum for new recorder-compatible profiles.

Generate the three 32 × 24 JPEGs described in the
[Ingenient verification recipe](../Ingenient/SPEC.md#writing-jpeg-frame-records).
Use video extensions `81 00 03 19 80 00 04 03` or
`81 00 03 19 82 00 00 00 20 00 18 00`. For audio use 512 zero
bytes per packet with extension `83 01 0c 02` or
`8c 00 01 0c 02 00 00 00`. Write channel 2 in each record. The
record order is video 40, audio 10, video 41, audio 11, video 42.
Use calendar time `2024-02-29 12:34:56` for the first three and
`2024-02-29 12:34:57` for the last two. The 16-bit counters are
`65510, 65520, 15, 33, 35` in record order. The first header style
starts at the first DHAV record. Prepend `DAHUA` and 1,019 zero
bytes for the second header style.

| Profile | File bytes | SHA-256 |
| --- | ---: | --- |
| 80 geometry, 83 audio, no preamble | 3,742 | `a29cbcf782621c42ee7a5e9ed40d7e066e6f9d7befb6e83bca8089a413ec27ec` |
| 82 geometry, 8C audio, DAHUA preamble | 4,786 | `7087e8aed6e7ae79d5e049e579951989b76dd20e961dbbe73650b6cc7f54ab8c` |

Given either test profile, FFmpeg 9.1 returns five unchanged packets,
MJPEG at 32 × 24 and mono PCM16LE at 8 kHz. The timestamps in packet
order are `1709210096000, 1709210096000, 1709210096040, 1709210097000,
1709210097000` in milliseconds. Use `-fps_mode passthrough` when
comparing decoded pictures across the timestamp gap. The three video
frames match the original JPEG sequence. Independent verification of
other codec identifiers, multiple simultaneous channels, encoder option
changes, private extensions and native DVR acceptance remains open.


## Native header sum and AVC with G.711 A-law

The checked native recordings use an additive checksum at fixed-header
byte 23. Sum the unsigned bytes at offsets 0 through 22 and write the
sum modulo 256. The extension byte count participates in the sum.
The extension data, coded payload and footer are outside its span.
Compute the sum after setting the type, subtype, channel, subnumber,
frame number, total length, calendar, counter and extension length.
For a remux with changed packet sizes, regenerate the repeated footer
length and the header checksum from the changed record.

For example, the fixed header
`44 48 41 56 F0 00 00 00 0C E1 00 00 70 01 00 00 3B 36 65 46 56 44 10 37`
describes a 368-byte A-law record with 16 extension bytes. Its first
23 bytes sum to `37` modulo 256. Its footer is `64 68 61 76 70 01 00 00`.
The `83 01 0E 02` extension names 8 kHz mono A-law. The audio payload
uses one encoded byte per sample.

The first 32 records of each of two DHAV recordings match this rule,
and their 64 footer sizes match the header sizes. Both samples start
with `DHAV` at byte zero. They use channel zero and codec `08` for
AVC. The table gives extension order and the geometry from their
video declarations. [FFmpeg ticket 6144 sample archive](https://samples.ffmpeg.org/ffmpeg-bugs/trac/ticket6144/).

| Sample | Record type | Records checked | Extension order | Media |
| --- | --- | ---: | --- | --- |
| `19.25.00-19.25.50[R].dav` | `FC` | 12 | `82 81 88` | AVC, 2592 × 1520, 15 fps |
| `19.25.00-19.25.50[R].dav` | `F0` | 20 | `83 88 96` | 8 kHz mono A-law |
| `85aa0-amphi-salle-2_salle-2_main_20161105110831_20161105111959.dav` | `FD` | 1 | `80 81 88 94` | AVC, 1920 × 1080, 25 fps |
| Same sample | `FC` | 20 | `80 81 94` | AVC, 1920 × 1080, 25 fps |
| Same sample | `F0` | 11 | `83 96` | 8 kHz mono A-law |

Keep the opaque extension values and order for the selected template.
In particular, `88` occurs with both media kinds. The `94` and `96`
fields are four bytes. Their non-type byte meanings require further
native captures. `81` carries the observed codec ID and integer frame
rate, and its second byte varies between the two native profiles.

Four generated transport vectors use AVC Annex B frames and A-law
silence to exercise the two extension families. Use four video access
units at each geometry, with keyframes at ordinals zero and two. The
first profile uses `82` geometry at 128 × 96 and 15 fps. The second
uses `80` geometry at 160 × 120 and 25 fps. Use one mono `F0` after
each video record and the matching `83` extension above. The audio
payloads use `D5` bytes. Sizes of 320 and 640 bytes are exercised.
Use the native extension order from the table, with a matching `FD`
for the first profile's synthetic keyframes. This fixture verifies
transport and does not establish a native first-profile `FD` layout.

The two single-channel vectors each give four video and four audio
packets with exact payload hashes in FFmpeg 9.1 and the managed reader.
The managed reader also verifies combined two-channel copies with and
without a 1,024-byte `DAHUA` preamble. It gives four streams in
first-appearance order and keeps all 16 packet payloads and key flags.
FFmpeg 9.1 maps the combined vectors to one video and one audio stream,
merging records across channels. The single-channel profile is the
checked choice for FFmpeg playback. Physical recorder acceptance,
other private extensions and native preamble metadata remain open.

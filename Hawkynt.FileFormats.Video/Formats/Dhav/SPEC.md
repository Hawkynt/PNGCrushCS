# Dahua DAV (DHAV) recording

Issue #1432. Read-only, as explicitly required by the issue's Writing section.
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
- No writer is exposed. There is no documented recorder-compatible muxer.
  The footer supports record validation; no on-disk seek index is known.
  Keyframes can be found by walking packets. Checksum semantics and the
  contents of uninterpreted extension types are not established; uninterpreted extensions
  are skipped, not presented as codec data. Older non-DHAV DAV is not claimed.

Real-device interoperability, codec/geometry changes within a channel, and multi-channel/subnumber semantics require
sample verification; synthetic tests alone do not establish either.

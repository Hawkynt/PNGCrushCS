# Cryo UBB2 (HNM5) container specification

Scope: #1227. This is a coded-packet container, not a picture or audio decoder.

## Wire layout

Little-endian integers. The 64-byte header begins with ASCII UBB2. Width and height are unsigned 16-bit integers at 8 and 10; file size, declared frame count and TAB offset are unsigned 32-bit integers at 12, 16 and 20. The sound fields at 24 and 26 are not reliable channel/depth declarations for HNM5. The frame allocation size is at 28; the remainder is reserved/copyright data. Keep the original header as container-private data.

Each superchunk begins with a 32-bit word: low 24 bits are the total size including four-byte prefix; upper byte is flags. Each child has an eight-byte header: 32-bit total size including header, two ASCII tag bytes and two flag bytes. IV is coded picture, PL palette, DD DPCM lookup table and SD coded audio. Preserve all child payloads and flags. Headerless UBB is not supported. An unknown child is refused by tag, not discarded. No assumption of independently decodable IV frames is made.

Expose one video stream (hnm5) and an audio stream (synthetic tag HNDA) when SD or DD occurs in a complete group. The sound header is not sufficient evidence of a stream: some files declare sound but contain none. Packet data is the child payload. Container-private packet data is five bytes: superchunk flags, two tag bytes, two child flag bytes. Both timestamps are the zero-based superchunk ordinal. In silent files the playback interval is 80 ms (time base 2/25, frame rate 25/2), as documented by ScummVM's HNM5 playback path. In audio-bearing files both time bases and the video frame rate remain unknown: the ordinal is a grouping coordinate, not elapsed time. The native sound path uses 22050 Hz DPCM with 16-bit reconstructed samples, but channel count and actual A/V timing require further evidence; no PCM claim is made. PL and IV share video stream 0, SD and DD audio stream 1. Packet order is on-disk order. The reader validates all children of a group before yielding any of that group, then reports malformed/truncated groups as InvalidDataException. Empty groups and unknown tags are refused. No allocation proportional to untrusted declared lengths.

A declared nonzero TAB offset bounds the sequential scan; the index is not interpreted. A zero-size superchunk terminates the stream; the declared frame count and TAB bounds are still checked. Mux is packet-copy only: accept these packet descriptors with contiguous group ordinals starting at zero, preserve flags/order, patch total size and frame count, omit the optional TAB index and terminate with a zero word. No native encoding, random-access index writing, or decoded playback is claimed. Header metadata and audio packet bytes are retained. For new fixture streams require a 64-byte UBB2 header supplied as container-private data rather than inventing undocumented header fields.

The general HNM4 wiki describes a 24-bit child size plus flag byte, while ScummVM's UBB2 reader uses the full 32-bit child size. This reader follows the latter UBB2-specific evidence; high child size bytes that would exceed the 24-bit parent group are rejected rather than guessed. The TAB payload layout is not documented by either reference; mux intentionally omits the index.

## Observable behaviour

- Given a UBB2 header and groups of PL, IV, DD and SD, when opened, then dimensions, tags, stream IDs, payloads, group ordinals and flags match the wire bytes.
- Given those packets, when remuxed and read again, then packet bytes, tags, order and ordinals agree.
- Given a truncated or malformed group after a complete group, when enumerated, then the complete group remains available and the next group is rejected.
- Given a silent clip (even with stale sound header fields), when streams are discovered, then only video is exposed with an 80 ms playback interval; given an actual audio child, then its opaque stream is exposed even if not declared.
- Given the wrong magic, when probed, then it is not accepted as UBB2.
- Given unknown tags or inconsistent group descriptors, when read or written, then reject rather than silently dropping them.

## Evidence and limits

- https://wiki.multimedia.cx/index.php/UBB and https://wiki.multimedia.cx/index.php/HNM4 — container layout.
- https://github.com/scummvm/scummvm/blob/master/video/hnm_decoder.cpp — GPL-3.0-or-later; HNM5 chunk identity and audio signalling, factual behaviour only, no code reused.
- https://ffmpeg.org/doxygen/trunk/hnm_8c_source.html — LGPL-2.1-or-later HNM4 only; confirms related framing but not UBB2 support.
- https://nihav.org/game_tool.html — GPL-3.0 na_game_tool 0.6.0 supports HNM5. No execution or real sample comparison yet; constructed fixtures are not oracle results. Decoded RGB, PCM, palette timing and Viewer playback remain unverified.

The optional `EncoderOracleTests.Ubb2PacketCopyCanBeReadByNihav` uses `NIHAV_GAME_TOOL` to run a synthetic full-frame fill-mode clip through na_game_tool, then checks RGB24 via FFmpeg. It is not a recorded successful run. A terminator before the declared frame count is treated as truncation.

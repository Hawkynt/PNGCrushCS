# Cryo UBB2 (HNM5) container specification

Scope: #1227. This is a coded-packet container, not a picture or audio decoder.

## Wire layout

Little-endian integers. The 64-byte header begins with ASCII UBB2. Width and height are unsigned 16-bit integers at 8 and 10; file size, declared frame count and TAB offset are unsigned 32-bit integers at 12, 16 and 20. The sound fields at 24 and 26 are not reliable channel/depth declarations for HNM5. The frame allocation size is at 28; the remainder is reserved/copyright data. Keep the original header as container-private data.

Each superchunk begins with a 32-bit word: low 24 bits are the total size including four-byte prefix; upper byte is flags. Each child has an eight-byte header: 32-bit total size including header, two ASCII tag bytes and two flag bytes. IV is coded picture, PL palette, DD DPCM lookup table and SD coded audio. Preserve all child payloads and flags. Headerless UBB is not supported. An unknown child is refused by tag, not discarded. No assumption of independently decodable IV frames is made.

Expose one video stream (hnm5) and an audio stream (synthetic tag HNDA) when SD or DD occurs in a complete group. The sound header is not sufficient evidence of a stream: some files declare sound but contain none. Packet data is the child payload. Container-private packet data is five bytes: superchunk flags, two tag bytes, two child flag bytes. Both timestamps are the zero-based superchunk ordinal. In silent files the playback interval is 80 ms (time base 2/25, frame rate 25/2), as documented by ScummVM's HNM5 playback path. In audio-bearing files both time bases and the video frame rate remain unknown: the ordinal is a grouping coordinate, not elapsed time. The native sound path uses 22050 Hz DPCM with 16-bit reconstructed samples, but channel count is inferred from the first audio child only when it contains a complete delta table, using the reference player's size heuristic. A/V timing remains unknown. PL and IV share video stream 0, SD and DD audio stream 1. Packet order is on-disk order. The reader validates all children of a group before yielding any of that group, then reports malformed/truncated groups as InvalidDataException. Empty groups and unknown tags are refused. No allocation proportional to untrusted declared lengths.

A declared nonzero TAB offset bounds the sequential scan; the index is not interpreted. A zero-size superchunk terminates the stream; the declared frame count and TAB bounds are still checked. Mux is packet-copy only: accept these packet descriptors with contiguous group ordinals starting at zero, preserve flags/order, patch total size and frame count, omit the optional TAB index and terminate with a zero word. No native encoding or random-access index writing is claimed. A separate picture decoder consumes IV/PL packets as specified below. Header metadata and audio packet bytes are retained. For new fixture streams require a 64-byte UBB2 header supplied as container-private data rather than inventing undocumented header fields.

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

## HNM5 picture decoding

Source: MultimediaWiki UBB compression description and HNM4 palette description; ScummVM behaviour resolves palette scaling and double-buffer initialisation. No GPL implementation is incorporated. Video is indexed 8-bit. PL records are (start, count, count RGB triples), with zero count meaning 256 and FF FF terminating the update. Each component is six bits, widened by multiplication by four as in ScummVM. Updates persist and are applied before the corresponding IV; previously emitted frames retain their palette snapshot. A stream requiring an external initial game palette cannot reproduce the original colours without it; undefined entries are black.

IV represents horizontal bands of height 2, 3 or 4. E0 followed by mode 2..47 selects the next band; it must begin at a row boundary. E0 01 ends the picture. Within a band: 20 n copies n+1 columns from the previous picture at the same coordinates; 60 reads one literal column; A0 n reads n+2 literal columns in column-major order; E0 00 n c fills n+1 columns. Other bytes encode a width-table index (low five bits) and a transform (upper three: reverse horizontal, reverse vertical, transpose). The width tables and mode offset descriptors are the factual tables published at https://wiki.multimedia.cx/index.php/UBB. The source address is the destination origin plus the decoded displacement. For transposed copies, horizontal/vertical reversal changes the corresponding source traversal direction. Current-picture copies traverse destination rows then columns. The two work buffers alternate; initially zero. All source addresses and destination bands must fit within the declared raster; malformed operands or missing end marker are rejected. No allocation based on the untrusted allocation-size field; reject rasters above 64 Mi pixels. End markers may leave untouched pixels in the alternating buffer, as in the playback implementation.

Given a palette update then an IV, return one indexed picture with its palette; PL alone does not return a picture. Given a later palette update and a copy-only IV, preserve the earlier frame's colours and return the new colours for the later frame. Given motion transforms and a known previous picture, return the specified transformed block. Given missing operands, invalid mode or a source/destination outside the raster, throw InvalidDataException. Native encoding remains outside scope (the issue describes a read-only game playback format).

The optional real-sample test uses `UBB2_SAMPLES` and `NIHAV_GAME_TOOL` to compare each managed RGB24 frame and the oracle's RGB24/PCM output before and after remux. Viewer tests use a constructed silent two-picture clip with a palette change; they cover stepping, packet-copy saving and HuffYUV AVI conversion. Native HNM5 transcoding into UBB2 from another codec is refused. No real corpus has been measured. Palette chunks following IV in the same group remain a limitation.

## HNM5 DPCM audio

ScummVM HNM4/5 playback establishes the following wire behaviour (GPL-3.0-or-later, factual specification only). The first SD or DD payload starts with 256 little-endian 16-bit deltas; each later DD replaces that table without resetting the predictors. Every remaining byte selects a delta to add modulo 65536 to its channel's previous sample, initially zero. Output signed PCM16 is interleaved by channel, at 22050 Hz. Stereo uses alternating independent predictors; a partial stereo sample frame is invalid. The playback probe assumes stereo when the first audio payload exceeds 512 + 2646 bytes, otherwise mono. This is a heuristic, not a normative header field; incomplete table data leaves the stream's channel count unknown. A caller may explicitly choose either channel count for the typed decoder. The generic video registry has no audio decoder interface, so Ubb2AudioDecoder exposes a typed packet-to-PCM API; mux still writes original coded payloads. Audio timestamps remain group ordinals until the playback timing model is verified.

Given a first audio chunk with a table and deltas, then decode with wrapping signed arithmetic; given a DD update, retain predictors across the update. Given a stereo chunk, use independent alternating predictors. Given a truncated table or odd stereo payload, reject before modifying decoder state.

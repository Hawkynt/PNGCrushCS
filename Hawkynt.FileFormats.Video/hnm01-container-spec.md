# Cryo HNM0 and HNM1 container contract

Scope: packet-level demux and packet-copy mux; no picture or sound codec is implied by a container registration. Issue [#1223](https://github.com/Hawkynt/PNGCrushCS/issues/1223) explicitly limits writing to fixture/legacy use. New picture encoding, game palette animation, audio decoding and viewer playback require separate codec support.

## Evidence

* [OpenRakis LOGO technical notes](https://github.com/OpenRakis/LOGO/blob/be486c4445f001bc07ee9493a77059ee4fbcdd68/LOGO.MD) (Apache-2.0) and its LOGO.HNM at the same revision: the actual file starts B4 01 55 56, has 39 outer records (one palette, 38 frame/control records), and ends at byte 18417. The issue's AA 01 55 56 is another size spelling of the same initial palette record. Do not copy game assets into this repository.
* [MultimediaWiki HNM1](https://wiki.multimedia.cx/index.php/HNM_(1)) documents the indexed superchunks, typed chunks and palette ranges. [HNM overview](https://wiki.multimedia.cx/index.php/HNM) distinguishes the two generations. All container integers below are little endian.
* [NihAV game tool](https://nihav.org/game_tool.html) 0.6.0 supports hnm0 and hnm1; GPL-3.0, oracle only. Its source archive could not be inspected here. FFmpeg's HNM demuxer is for version 4, not these formats; the linked FFmpeg Cryo sample directory describes later games.
* No independent HNM1 sample or executed oracle result is available yet. The HNM1 wire contract is derived from the wiki, not a measured compatibility claim.

## HNM0

The first record is the initial palette, not a separate fixed magic header. Each record has a 16-bit total size including itself. The first record starts with the palette ranges (start byte, count byte, RGB triples; FF start terminates). Preserve the entire palette payload, including any padding, as codec private data. Subsequent record payloads begin with two 16-bit video/control words; retain each intact, including zero-change records. The viewport is 320 by 200, indexed 8-bit. Game-controlled timing and keyframe independence are not established by the container; do not claim a rate or random-access points. No audio.

Probe accepts the issue's AA 01 55 56 and the observed B4 01 55 56, not arbitrary 16-bit chunk sizes. Reject malformed palettes when opening. A zero-sized terminal record, if present, must be the final two bytes; preserve it as container private data. The observed sample has no terminal record.

## HNM1

A 16-bit total header size is followed by palette ranges (start, count, RGB triples; zero count means 256, FF FF terminates), FF padding, and a table of 32-bit offsets relative to the header end. First offset is zero, last is the end of the last superchunk. Header sizes 006C and 4000 are the known probe values. Require a valid palette prefix for detection. Reject non-increasing indexes; packet walking checks actual sizes against the index. A final index beyond available bytes is allowed when opening a truncated file, so preceding complete packets remain readable.

A superchunk starts with a 16-bit total size. Its typed chunks have a 16-bit tag and a 16-bit total size including both words. The video record is the remaining payload, with at least four bytes; bits 12–14 of its first word are zero. Preserve the video record verbatim. Typed pl palette updates, sd VOC fragments, pt/kl game records and other typed chunks are preserved in original order as packet-local container private data on the video packet. The entire typed prefix is retained so remuxing can preserve interleave and unknown game data. Each sd payload is additionally exposed as an opaque audio packet on stream 1 (tag VOC followed by a space), preceding its associated video packet. VOC fragments are not individually complete VOC files; no PCM conversion or invented sample rate. The initial palette including terminator is codec private data. The original header size is retained as two bytes of stream container private data. Video is hnm1, 320 by 200 indexed 8-bit; no invented frame rate, PTS, DTS or independent keyframe flag where not established.

## Writer and failure contract

Mux accepts the original coded stream descriptions and packets, including initial palette bytes and typed prefixes. It emits HNM0 sized records or HNM1 indexed superchunks; HNM1 offsets are recalculated and the original known header size is padded with FF. For HNM1, audio packets must exactly match the sd fragments in the following video packet's prefix, in order; unmatched audio or unsupported stream tags are rejected, not silently dropped. The writer does not create coded pictures or VOC data, and does not promise that arbitrary new game clips play. Both writer and reader reject invalid sizes, missing frame headers and malformed typed chunks without allocating from untrusted sizes. No index-seeking API is added; index validation and forward iteration are supported.

## Observable behavior

* Given sized HNM0 records with an initial palette, when demuxed, then the palette and each frame/control payload survive packet-copy mux byte-for-byte.
* Given an indexed HNM1 superchunk with palette update, sound fragment, game chunk and video record, when demuxed, then audio precedes video and all typed bytes remain available to remux unchanged.
* Given a truncated final superchunk, when enumerated, then complete preceding packets are returned and an InvalidDataException reports the cut.
* Given a corrupt palette, index, record size, or mismatched audio fragment, when parsed or muxed, then it is rejected rather than reading or writing beyond the record.
* Given no oracle execution, when published, then the writer's conformance is marked none and sample/codec/viewer verification remains open.

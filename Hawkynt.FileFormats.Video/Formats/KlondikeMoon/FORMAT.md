# Klondike Moon VID / SEQ / SFX (#1303)

## Evidence and scope

- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Klondike_Moon_FMV) describes the initial VGA palette, 320 × 200 uncompressed indexed picture and subsequent RLE updates.
- [Reverse-engineering report, April 2025](https://codecs.multimedia.cx/2025/04/) corroborates the raw initial picture and RLE coding.
- [NihAV game tool](https://nihav.org/game_tool.html) supports VID from version 0.4.0; the issue identifies 0.6.0 (GPL-3.0) as the oracle. Its archive was not retrievable during this investigation. No source was copied or translated.
- [Sample directory](https://samples.ffmpeg.org/game-formats/klondike-moon-fmv/) lists CRYSZONE, MAINMENU and VENDOR triplets. Binary downloads were unavailable during this investigation.

Sourcing rung 4: public reverse-engineering description. The incompatible rung-2 oracle is identified but could not be inspected or executed. No compatible implementation was located.

## Documented byte layout

VID starts with a VGA palette (256 RGB entries, three bytes each), then 64,000 indexed pixels. Subsequent data consists of update chunks with a two-byte absolute image offset, followed by tokens:

| Token | Meaning |
| --- | --- |
| FF FF | End of update chunk |
| FF value count | Repeated pixel value, count repetitions |
| 00–FE | Literal pixel index |

The offset bytes, palette components, pixels and token bytes are retained verbatim. The parser does not infer frame boundaries from individual update chunks, interpret the offset byte order, scale palette components, or infer a playback rate. A chunk is not necessarily a frame. The available text does not establish how SEQ controls grouping or timing, whether palettes change, or how SFX audio is timed. SFX is described only tentatively as unsigned 8-bit PCM.

## Observable behaviour

- Given an explicitly selected VID with its complete initial palette and picture, opening exposes the two original byte ranges without expanding the palette.
- Given a VID containing complete update chunks, walking the updates returns each complete encoded chunk (offset, tokens and terminator) in file order, without copying or claiming presentation timestamps.
- Given a truncated initial picture, opening fails with InvalidDataException. Given a truncated update, enumeration returns preceding complete chunks and then fails with InvalidDataException; it never yields the incomplete chunk.
- Given explicitly supplied SEQ and SFX companions, the triplet reader retains both unchanged. No companion format or timing is inferred.
- Given no reliable magic, no automatic registry signature claim is made.

## Update pixel expansion

The RLE grammar also defines the pixel sequence independently of the two-byte offset. `DecodeUpdatePixels` accepts exactly one complete encoded chunk, skips the offset bytes without interpreting them, and expands literals and runs into a caller-provided destination. The caller must determine where that destination lies in the picture. The result is the number of pixel indices written; bytes beyond that count are unchanged. A zero run count contributes no pixels, following the documented count grammar.

- Given a chunk with literals and repeats, expansion returns their concatenated indices, including a repeat count of FF.
- Given an incomplete token, absent terminator, trailing data after the terminator, or an output that exceeds either the destination or a whole 320 × 200 picture, expansion throws InvalidDataException. The destination may contain partial output on failure.
- Given an empty update terminated immediately after the offset, expansion returns zero.

This is chunk-local decoding only, not a reconstruction of video frames.

## Refusals and remaining work

This is an evidence-bounded structural extractor, not a registered video container or a frame decoder. It does not claim playback, audio decoding/interleave, palette update semantics, seeking, muxing or fixture writing. The game format is read-only per the issue; even a fixture writer needs evidence of the SEQ contract. Keep #1303 in the missing-format ledger until real triplet demux is available.

Recover the oracle/source archive and sample bytes, derive frame grouping, offset endianness, palette scaling, SEQ and SFX semantics, then add the registry adapter and bit-exact oracle vectors. Compare all three sample triplets with na_game_tool and add viewer tests once the playback contract is established.

## Original corpus verification

The FFmpeg [published checksum manifest](https://samples.ffmpeg.org/game-formats/klondike-moon-fmv/md5sum) is accessible even when its binary files are not. Set `KLONDIKE_MOON_SAMPLES` to a directory containing all nine original files (CRYSZONE, MAINMENU, VENDOR; each with .VID, .SEQ and .SFX). The opt-in conformance fixture checks the published MD5 values before parsing. MD5 here identifies historical sample bytes, not a security guarantee.

Given an authenticated-by-checksum triplet, the test opens the three files, checks byte preservation of both companions and reconstructs the original VID from its initial palette, initial indices and ordered update chunks. Each update must expand within the maximum picture size. This checks structural compatibility on original files when available; it is not a frame or audio oracle. A failure is evidence requiring investigation, not justification to discard trailing bytes or invent frame boundaries. Without the sample directory the tests are inconclusive.

The 0.4.0, 0.5.0 and 0.6.0 game-tool archives could not be retrieved; the original sample bytes also remain inaccessible. The original-corpus fixture has therefore not been executed.

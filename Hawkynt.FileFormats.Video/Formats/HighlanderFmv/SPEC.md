# Highlander FMV (PC prototype)

## Sources and license

[MultimediaWiki](https://wiki.multimedia.cx/index.php/Highlander_FMV) and [reverse-engineering notes, 2022-10-15](https://codecs.multimedia.cx/2022/10/looking-at-yet-another-game-format/) identify the format and the original clips inside the PC prototype's `mov.dat`.
The historical NihAV revision [ff6a914f](https://github.com/Pheo/nihav/commit/ff6a914f5b07a9c62d7624fb6dd9f1fc093e82ca) retains its [demuxer](https://github.com/Pheo/nihav/blob/ff6a914f5b07a9c62d7624fb6dd9f1fc093e82ca/nihav-game/src/demuxers/hl_fmv.rs), [decoder](https://github.com/Pheo/nihav/blob/ff6a914f5b07a9c62d7624fb6dd9f1fc093e82ca/nihav-game/src/codecs/hl_fmv.rs) and [AGPL-3.0 license](https://github.com/Pheo/nihav/blob/ff6a914f5b07a9c62d7624fb6dd9f1fc093e82ca/COPYING).
Rung 2 applies: use the wire behavior and format-defined numerical palette only, not the implementation. The later [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0 per issue #1279, Highlander support introduced in 0.2.0) is the intended independent executable oracle; its archive could not be retrieved here.

## Wire contract

The file consists of consecutive chunks. Each prefix is four ASCII bytes followed by a little-endian unsigned 32-bit **payload** length.

| Type | Payload | Meaning |
| --- | --- | --- |
| FMV* | empty | mandatory initial marker |
| VID3 | compressed picture | independent 320 × 240, fixed palette |
| AUD1 | PCM bytes | unsigned 8-bit mono PCM, 22050 Hz |
| END* | empty | terminator |

Two streams are implicit, even if audio has no packets: video at index 0 (local tag HLFM, native codec ID hl-fmv-video), audio at index 1 (AUD1 on disk, standard WAVE format tag 1 and codec ID pcm_u8 in the registry). Its derived 16-byte PCM WAVEFORMAT description is not stored in FMV but permits AVI packet copying; only this exact description or an empty one is accepted for writing. Video has time base 2/25 seconds and rate 25/2 frames/second; timestamps are frame ordinals. Audio has time base 1/22050 and timestamps count bytes/samples. All packets are independent. There is no stored index or explicit duration. Reject a missing terminator, nonempty marker, trailing bytes and unknown chunk; these are deliberate strict framing checks beyond the historical tool's EOF behavior.

## Picture coding

A VID3 payload starts with a 32-bit little-endian count of bytes in its outer compressed stream, excluding the count itself. The count must fit within the packet; only those bytes feed the decoder. Two successive, independently reset history expansions recover the block commands. Each expansion starts with an all-zero 32768-byte history and two zero preceding bytes. The next history slot is the XOR of the last byte with the byte before it shifted left seven bits. Each control octet supplies eight flags, least significant first: **zero** consumes a literal and records it in the slot; **one** emits the current slot value. (The wiki reverses the flag polarity; the historical decoder confirms zero means literal.) Update the two preceding bytes with each emitted value. When a literal is requested after input exhaustion, finish the final partial control group. Do not write past the bounded buffers: first expansion at most 76800 bytes, second at most 81600 bytes.

Paint 4800 blocks in row-major block order, each 4 × 4 pixels. A command octet selects the following number of color indices and the row-major pattern below. Digits are zero-based indices into the command's following color values, not actual colors.

| Command | Colors | Pattern rows |
| --- | --- | --- |
| 0 | 1 | 0000 / 0000 / 0000 / 0000 |
| 1 | 2 | 0101 / 1010 / 0101 / 1010 |
| 2 | 2 | 0101 / 1111 / 0101 / 1111 |
| 3 | 2 | 0101 / 0000 / 0101 / 0000 |
| 4 | 2 | 0000 / 0101 / 0000 / 0101 |
| 5 | 2 | 1111 / 0101 / 1111 / 0101 |
| 6 | 5 | 0102 / 1314 / 0102 / 2424 |
| 7 | 8 | 0123 / 1032 / 4567 / 5476 |
| 8 | 16 | sixteen consecutive indices in row-major order |

A missing command, missing color or command outside 0–8 is invalid. The fixed 256-entry RGB palette uses six-bit components, expanded to eight bits by bit replication. The factual 768-component table is recovered from the pinned historical decoder. No palette-update chunk exists. No inter-picture state is needed.

## Observable behaviour

- Given a valid header and interleaved chunks, demux returns the two implicit streams, original payloads in file order, independent video frame ordinals and cumulative audio timestamps, all key frames.
- Given a complete prefix followed by an incomplete header or payload, lazy enumeration returns complete preceding packets then reports InvalidDataException.
- Given a legal picture covering all nine block patterns, decode returns exact indexed pixels and the fixed palette. Both literal and history-hit flags work; history is reset between layers and pictures. Oversized or incomplete data fails in a bounded way.
- Given compatible video and optional audio input and packets in file order, remux reproduces the markers, chunk order, lengths and packet bytes. No raw image encoding is advertised: this game format's writer only copies coded pictures. For fixtures, a legal picture can be constructed using command 0 and literal-only expansion layers.
- Unknown chunks, arbitrary timing, palette updates and auxiliary streams are refused by name; seeking uses a sequential scan, not a stored index.

## Verification limits

Synthetic tests are derived from these wire rules, not captured from a running oracle. Real clips `0010.fmv` and `0260.fmv` are named by the historical NihAV tests but were not retrieved. The reference reports MD5 words 369659f0 417ad3a7 c62dfc6f 6e5fe871 for its 0260.fmv test through frame 10; this cannot be replayed without the input. Verify original movies and legal synthetic fixtures against na_game_tool before claiming external conformance. No code from NihAV is reused.

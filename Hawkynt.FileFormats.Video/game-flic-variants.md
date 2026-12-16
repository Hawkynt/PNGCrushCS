# Game-specific FLIC wrappers (#1269)

## Stargunner packed FLC (PGBP)

This is a byte-pair-compressed file, not a new picture codec. The same envelope is used for non-video resources in the Stargunner DLT archive. A video probe must therefore verify the expanded FLC header, not just the envelope identifier.

All integral fields in the envelope are little-endian. The first four bytes are ASCII PGBP, followed by a u32 expanded byte count. Each subsequent block begins with a u16 compressed byte count (excluding the count itself). A block represents up to 4096 expanded bytes; the last represents the remaining bytes. The compressed block is at most 4352 bytes and consists of one or more dictionary/token groups:

- Start each group with 256 identity symbols.
- Dictionary control 0..127 describes the next control+1 entries. Control 128..255 skips control-127 identity entries and, unless that reaches index 256, describes one entry.
- Each described entry contains a first symbol; if different from the entry index, a second symbol follows and the entry represents their concatenated expansion.
- After all 256 entries, a u16 token count precedes that many symbols. Expand each symbol recursively, in left-to-right order, until identity symbols are reached. Reject cyclic dictionaries used by tokens, truncated groups, excess expansion, mismatched block lengths, and trailing data.
- The expanded stream must be an Autodesk FLC (magic AF12 at offset 4); all video metadata, packet boundaries, timestamps, palette and image decoding are delegated to the existing FLIC implementation. No additional audio stream is defined by this envelope.

For resource safety, expanded files above 256 MiB are refused by name. Detection inspects only the first dictionary/token group(s) necessary to obtain the inner header prefix, within the registry's 4096-byte probe window; malformed or non-FLC prefixes do not match. Full expansion validates block boundaries before exposing the existing lazy FLIC packet walk. An outer truncation is rejected during open; a complete envelope containing a truncated FLC reports the existing reader's lazy frame error.

Writing is not exposed as a new video muxer: the issue specifies read-only game playback and ordinary FLC is the conversion target. For tests, an identity dictionary can represent uncompressed bytes using the three controls/entries FF 80 FE followed by a u16 token count and the bytes. This is a legal PGBP envelope, not a new compression algorithm.

### Observable behaviour

- Given a packed FLC with two frames, when opened through the video reader, then streams, frame payloads, timestamps and decoded images equal those of the unpacked file.
- Given a dictionary with a substituted pair, when expanded, then its two symbols appear in order; dictionaries reset between groups and blocks.
- Given PGBP containing a non-FLC resource, when probed, then the video format is not claimed.
- Given a malformed envelope (short block, cyclic pair, excess output or trailing bytes), when opened, then InvalidDataException is raised without uncontrolled allocation or recursion.

## Remaining variants (not supported by this specification revision)

| Variant | Established facts | Missing evidence |
| --- | --- | --- |
| Alien Virus ANI | 3333 header tag, FLI-like data, irregular subchunk lengths | exact correction rules and timing |
| Bureau 13 | FLI headers and chunks interspersed with PCM, possible geometry changes | record headers, audio parameters, segment timing |
| Hammer of the Gods C13 | LZSS-compressed FLI | exact LZSS framing and history rules |
| Origin FORM/FLIC | IFF INTR/ENDG wrapper around FLIC | chunk layout, speed/audio semantics |
| Conquest Earth FLH | AF43/1234, 15/16-bit video, RNC-compressed frames and audio | packet layout, RNC variant, colour and audio timing |

Do not register signatures alone for these variants. The Origin Flic Codec wiki linked by the issue describes Crusader AVI codecs, not the Ultima IFF container.

## Provenance and verification

- [DLT format, compression section](https://moddingwiki.shikadi.net/wiki/DLT_Format) (reverse-engineering by The_coder; explanation by Adam Nielsen).
- [Camoto gamecompjs](https://github.com/camoto-project/gamecompjs), `cmp-bpe-stargunner`, GPL-3.0: behavioural reference only (rung 2); no code copied.
- [NihAV game tool](https://nihav.org/game_tool.html) and [FLIC variants investigation](https://codecs.multimedia.cx/2025/12/na_game_tool-more-flicy-formats/), GPL-3.0 implementation, behavioural reference only.
- [Origin IFF investigation](https://codecs.multimedia.cx/2025/02/na_game_tool-penultimate-letter/).
- [FLIC format](https://compuphase.com/flic.htm), inner format.
- Constructed fixtures are not real game samples or captured oracle output. External comparison with Camoto and na_game_tool and viewer playback remain unverified.

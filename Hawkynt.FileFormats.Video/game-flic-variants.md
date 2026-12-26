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

The muxer wraps an Autodesk AF12 file around the supplied FLIC video packets, then compresses that file with PGBP. Its standard palette depth is 8 bits. The FLX dialect stores 16 in the header and uses RGB555 pixels. The standalone pack operation accepts complete AF12 source bytes and preserves their header, prefixes, frame chunks and trailing data through expansion, including the legacy stored depth values 0 and 15. DTA AF44 files require their own container.

For each 4096-byte block the encoder starts with the source bytes as literal tokens. A byte absent from those tokens can name a nonoverlapping pair. A replacement can use literals and earlier pairs, so every dependency expands in order and
terminates. The encoder bounds pair nesting for readers with a 32-entry reconstruction stack. It
may split a block into shorter groups when the combined representation saves bytes. A block can use
the identity dictionary when pair substitution would produce an equal or larger payload. In wire
order an identity dictionary uses FF 80 FE followed by a u16 token count and the literal bytes.

### Observable behaviour

- Given a packed FLC with two frames, when opened through the video reader, then streams, frame payloads, timestamps and decoded images equal those of the unpacked file.
- Given ordinary FLIC packets, when muxed as Stargunner, then PGBP expansion yields an AF12 file with matching picture data and timing.
- Given an AF12 source with metadata or multiple 4096-byte blocks, when packed and expanded, then every source byte is recovered.
- Given repeated data with available pair symbols, when packed, then the payload uses fewer bytes than an identity dictionary.
- Given a dictionary with a substituted pair, when expanded, then its two symbols appear in order; dictionaries reset between groups and blocks.
- Given PGBP containing a non-FLC resource, when probed, then the video format is not claimed.
- Given a malformed envelope (short block, cyclic pair, excess output or trailing bytes), when opened, then InvalidDataException is raised without uncontrolled allocation or recursion.

## Origin FORM/FLIC (Ultima VII intro and ending archives)

The Exult technical notes (docs/u7tech.txt, Common File Formats, IFF) establish the following layout independently of NihAV. FORM has a big-endian u32 size excluding its first eight bytes and a four-byte form type INTR or ENDG. Each child has a four-byte type, big-endian u32 payload size, payload and one alignment byte if the payload size is odd. Each payload starts with an eight-byte zero-padded object name. A FLIC object carries an Autodesk AF11 or AF12 FLIC directly after that name, as confirmed by Exult's flic/playfli.cc. The issue's signature requires FLIC as the first object.

Each FLIC object is a separate video stream with its own dimensions, frame count and local timeline; the archive is not a continuous movie. Enumerate objects in storage order, with stream indices matching that order. Delegate standard FLIC packet extraction and timing to FliReader. Actual game playback speed overrides and the external script controlling the sequence are not specified by these sources and are not inferred. Non-FLIC objects (speech, fonts, shapes, or unknown chunks) are preserved as opaque data streams, one packet per object, with their original four-character tags and object names; speech decoding and synchronization are not claimed. A named object shorter than eight bytes, a truncated object, invalid FORM size or missing alignment byte is rejected. An embedded FLIC truncated within its declared object boundary reports the existing lazy frame error.

The archive has two authoring paths. A complete-object packer takes the four-byte form type and the ordered named objects. The first object is FLIC, every FLIC payload carries a valid AF11 or AF12 header, and the original name bytes, payload and odd alignment byte are written verbatim. This is the path for preserving prefixes, ring frames, undocumented fields and opaque resources.

The packet muxer carries one object per stream in stream order. The form type comes from the reader's typed container metadata and defaults to INTR when absent. A video stream writes a FLIC object, and an opaque data stream writes the tag declared by its codec field and requires exactly one packet. The name is its original eight bytes when present, or an ASCII stream name padded with zero bytes. For packet-authored objects the odd alignment byte is zero. A 1/70 second clock selects indexed AF11 with the native fixed 16-bit delay in jiffies. Other clocks select AF12, whose frame delays are expressed in milliseconds and whose supported pixel representations are indexed 8-bit and Autodesk RGB555 FLX. Resource contents are transported without interpreting external game scripts.

### Observable behaviour

- Given INTR or ENDG with complete named objects, when packed, then the form type, object order, name bytes, alignment and full object data survive byte for byte.
- Given named FLIC packet streams with both native clocks and an interleaved opaque resource, when muxed then demuxed, then frame data, local timing, codec dialect and resource data match.
- Given an unknown form type, an invalid inner header, or a resource missing its single packet, the writer rejects the input.
- Given a different IFF form type or a changed FLIC signature, the probe does not claim it.

References: [Exult technical notes](https://github.com/exult/exult/blob/master/docs/u7tech.txt), [Exult FLIC loader](https://github.com/exult/exult/blob/master/flic/playfli.cc), [Exult IFF reader](https://github.com/exult/exult/blob/master/files/IFF.cc). GPL-2.0-or-later implementation, rung 2 behavioural evidence only; no translated code.

NihAV Game Tool 0.6.0 decoded both newly written 320×200 AF11 archives through its `origin-fli` plugin. Each archive contains one red and one green animation and an odd-sized font object. The decoded pixels match the test's expected RGB values. The separately tested object packer preserves the original framing bytes, including names with non-ASCII bytes, an odd resource padding byte and an inner ring frame. The publicly archived 1991 Black Gate demo uses separate shapes, palettes and sound assets, so validation against a retail `INTRO.DAT` or `ENDGAME.DAT` remains open. [Autodesk author Jim Kent's FLIC article](https://jacobfilipp.com/DrDobbs/articles/DDJ/1993/9303/9303a/9303a.htm). [NihAV Origin investigation](https://codecs.multimedia.cx/2025/02/na_game_tool-penultimate-letter/). [Black Gate demo archive](https://archive.org/details/UltimaViiTheBlackGateDemo).

## Alien Virus ANI (3333)

The NihAV author's December 2025 investigation describes this as an ordinary FLI with a changed tag and subchunk length discrepancies of one byte in either direction. The issue identifies the tag as 0x3333 at offset 4. Interpret the remaining header and outer frame boundaries as standard FLI; use the existing FLIC reader and its codec. This is an evidence-limited interpretation, not verified against a game sample.

For each frame, prefer a completely consistent standard subchunk layout (declared subchunk count and exact exhaustion of the outer frame payload). Otherwise, search for layouts in which each subchunk's actual length is its stored length, one less or one more, at least six bytes, and all subchunks exactly fill the frame. Only a unique layout may be normalized. If no layout exists, multiple layouts exist, or the search exceeds 65536 states, refuse the frame with InvalidDataException. Rewrite only the subchunk length fields and leave their types and contents unchanged. This bounded recovery rule is an independent inference from the published discrepancy, not an asserted reproduction of NihAV's correction algorithm. Unknown chunks are not interpreted by the container.

Given a 3333 animation with valid standard chunks or a uniquely recoverable one-byte size discrepancy, when demuxed, then the ordinary FLIC payload and local timing are returned. Given malformed, ambiguous or truncated data, when the affected frame is reached, then reject it without dropping preceding complete packets. No game-specific writer is registered.

Reference: [NihAV author's FLIC variants investigation](https://codecs.multimedia.cx/2025/12/na_game_tool-more-flicy-formats/), December 27, 2025 (rung 4 published reverse-engineering description; unavailable rung 2 source). Standard FLI framing is reused from the repository. Real samples, exact timing and recovery equivalence with na_game_tool remain unverified.

## Remaining variants (not supported by this specification revision)

| Variant | Established facts | Missing evidence |
| --- | --- | --- |
| Bureau 13 | FLI headers and chunks interspersed with PCM, possible geometry changes | record headers, audio parameters, segment timing |
| Hammer of the Gods C13 | LZSS-compressed FLI | exact LZSS framing and history rules |
| Conquest Earth FLH | AF43/1234, 15/16-bit video, RNC-compressed frames and audio | packet layout, RNC variant, colour and audio timing |

Do not register signatures alone for these variants. The Origin Flic Codec wiki linked by the issue describes Crusader AVI codecs, not the Ultima IFF container.

## Provenance and verification

- [DLT format, compression section](https://moddingwiki.shikadi.net/wiki/DLT_Format) (reverse-engineering by The_coder; explanation by Adam Nielsen).
- [Camoto gamecompjs](https://github.com/camoto-project/gamecompjs), `cmp-bpe-stargunner`, GPL-3.0: behavioural reference only (rung 2); no code copied.
- [NihAV game tool](https://nihav.org/game_tool.html) and [FLIC variants investigation](https://codecs.multimedia.cx/2025/12/na_game_tool-more-flicy-formats/), GPL-3.0 implementation, behavioural reference only.
- [Origin IFF investigation](https://codecs.multimedia.cx/2025/02/na_game_tool-penultimate-letter/).
- [FLIC format](https://compuphase.com/flic.htm), inner format.
- The [2005 freeware release](https://www.dosgamesarchive.com/file/stargunner/stargunnerfreeware)
  contains four PGBP cutscenes at zero-based DLT entry indices 299 through 302. Their 2,799 declared
  frames use 320×200 or 320×240 palettised pictures. Managed expansion matched Camoto
  commit `46a612c` byte for byte, and Camoto recovered the identical AF12 files after repacking.
  The conformance test takes the packed entries as `{index}.pgbp.flc` in
  `STARGUNNER_PGBP_SAMPLES` and checks Camoto's expanded byte digests.
- NihAV Game Tool 0.6.0 decoded both pictures in a freshly muxed indexed animation. Camoto expanded
  a newly authored RGB555 file and FFmpeg recovered its four RGB555 words exactly.
- The other FLIC wrappers still require real samples or independent comparison.

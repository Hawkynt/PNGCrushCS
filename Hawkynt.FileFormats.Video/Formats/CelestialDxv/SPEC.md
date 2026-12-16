# Celestial Impact DXV — packet framing (#1211)

## Evidence and scope

- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Celestial_Impact_DXV) documents a 32-bit frame count followed by frames, each with a 32-bit compressed payload length. Each payload expands to 141172 bytes, including a 400 × 300 indexed picture, a 768-byte palette and other data. The high bit of an RLE control selects literal or repeat, and its low seven bits specify the length.
- [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html) identifies the format as `dxv`; its author's [research notes](https://codecs.multimedia.cx/page/5/?title=HQX) confirm that the palette and unknown data are compressed together with the picture. The archive could not be retrieved in this environment. No LGPL-compatible implementation of this particular DXV was found (Resolume DXV is unrelated). Rung 4 for framing, rung 2 oracle identified but not executed; no external implementation code reused.
- [Game distributions](https://www.indiedb.com/games/celestial-impact/downloads) are a candidate source for the original intro, not an inspected sample corpus.

The description does not identify byte order, opcode polarity, offsets/order of the decoded fields, palette component interpretation or playback rate. Do not invent these. This first increment transports the entire compressed record, including the unknown data. No separate audio stream, picture decoder, encoder or arbitrary new playable movie is claimed.

## Container contract

- No magic. Require explicit format or a .dxv file name; a signature-only probe returns no opinion.
- For a complete file, select the byte order whose count and nonzero lengths consume the file exactly. If both byte orders fit but differ, refuse the ambiguous framing. This is structural inference, not a claim that the original game has two variants. Preserve the selected order as one byte of stream container-private data (0 = little, 1 = big). For damaged files, select an order only when the first complete frame is unambiguous; otherwise refuse rather than guess. A zero-frame file or a zero-size frame is refused.
- One video stream, 400 × 300, 8-bit indices, package-local tag `DXV ` and codec id `dxv`. The time base and rate are unknown; packet ordering follows frame ordinal (no fabricated wall-clock timestamps). Each complete payload is an independent frame record. No external index is known.
- Enumerate the framed data as slices of the original buffer, without allocating from the untrusted count or sizes. If a length runs past the end, throw InvalidDataException at that record, after any complete records. Reject trailing bytes after the declared frame count.
- Packet-copy mux only: accept one matching stream and the preserved byte-order marker. Reject foreign streams, explicit timing and unsupported packet-level metadata. Write the actual packet count and lengths in that order. No raw frame encoder. The writer does not validate opaque RLE syntax; it preserves it byte for byte.

## Observable behaviour

- Given a structurally unambiguous two-record fixture, when demuxed, then the stream geometry and count match and both packets are returned in order.
- Given the demuxed stream and packets, when muxed, then every byte of the fixture is recovered.
- Given an unambiguous first record followed by a truncated record, when enumerated, then the first record is available and the next move raises InvalidDataException.
- Given unrelated streams or a missing byte-order marker, when muxing, then the operation refuses instead of losing information.
- Given a signature-only probe, then DXV is never positively identified.

## Outstanding verification

Extract an original intro from a game distribution and inspect the NihAV reader to settle the exact endian and RLE semantics. Compare RGB24 frames against `na_game_tool -f dxv input.dxv output.avi`. Verify packet copy against the original and the oracle. Add a decoder and Viewer playback/conversion coverage after establishing palette layout. The synthetic framing cases are not independent oracle evidence.

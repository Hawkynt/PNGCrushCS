# Celestial Impact DXV — packet framing (#1211)

## Evidence and scope

- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Celestial_Impact_DXV) documents a 32-bit frame count followed by frames, each with a 32-bit compressed payload length. Each payload expands to 141172 bytes, including a 400 × 300 indexed picture, a 768-byte palette and other data. The high bit of an RLE control selects literal or repeat, and its low seven bits specify the length.
- [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html) identifies the format as `dxv`; its author's [research notes](https://codecs.multimedia.cx/page/5/?title=HQX) confirm that the palette and unknown data are compressed together with the picture. The archive could not be retrieved in this environment. No LGPL-compatible implementation of this particular DXV was found (Resolume DXV is unrelated). Rung 4 for framing, rung 2 oracle identified but not executed; no external implementation code reused.
- [dexvert DXV detector](https://github.com/Sembiance/dexvert/blob/a9fe8564c2e0b1aae1631529debc871bd0f6c6e9/src/format/video/celestialImpactDXV.js) (public-domain Unlicense) establishes little-endian count and size and a 282344-byte maximum compressed frame. Its identification-only frame-count and file-size thresholds are not format limits. No implementation code reused.
- [dexvert sample archive](https://sembiance.com/fileFormatSamples/video/celestialImpactDXV/) lists the original [intro.dxv](https://sembiance.com/fileFormatSamples/video/celestialImpactDXV/intro.dxv) (22,520,527 bytes, listed 20 January 2026). The directory is accessible but binary retrieval failed. The sample has not been inspected or redistributed.

The combined sources establish byte order but not opcode polarity, offsets/order of the decoded fields, palette component interpretation or playback rate. This increment transports the entire compressed record and exposes bounded raw RLE expansion only when the documented output length uniquely establishes the control interpretation (or both interpretations yield identical bytes). No separate audio stream, picture decoder, encoder or arbitrary new playable movie is claimed.

## Container contract

- No magic. Require explicit format or a .dxv file name; a signature-only probe returns no opinion.
- Count and lengths are unsigned 32-bit little-endian. Reject a zero count, zero-size frame or a compressed frame exceeding 282344 bytes. No byte-order marker is needed.
- One video stream, 400 × 300, 8-bit indices, package-local tag `DXV ` and codec id `dxv`. The time base and rate are unknown; packet ordering follows frame ordinal (no fabricated wall-clock timestamps). Each complete payload is an independent frame record. No external index is known.
- Enumerate the framed data as slices of the original buffer, without allocating from the untrusted count or sizes. If a length runs past the end, throw InvalidDataException at that record, after any complete records. Reject trailing bytes after the declared frame count.
- Packet-copy mux only: accept one matching stream without private header data. Reject foreign streams, explicit timing and unsupported packet-level metadata. Write the actual packet count and lengths little-endian. No raw frame encoder. The writer does not validate opaque RLE syntax; it preserves it byte for byte.

## Raw RLE expansion

Each nonzero seven-bit count is either a literal byte count or a repeat count followed by a single byte. Expand into exactly 141172 bytes and consume the entire payload. Since the documented control polarity is unspecified, check both polarities and return the record only when exactly one interpretation succeeds or both produce identical bytes. Reject zero-length operations (semantics unestablished), malformed data, short or overlong expansion and differing ambiguous results. This is a raw-record utility, not a registered picture decoder or a claim that both polarities occur in the game.

## Observable behaviour

- Given a little-endian two-record fixture, when demuxed, then the stream geometry and count match and both packets are returned in order.
- Given the demuxed stream and packets, when muxed, then every byte of the fixture is recovered.
- Given a complete first record followed by a truncated record, when enumerated, then the first record is available and the next move raises InvalidDataException.
- Given unrelated streams or foreign private header data, when muxing, then the operation refuses instead of losing information.
- Given a synthetic mix of literal and repeat records, when expanded, then the full 141172-byte record matches the independently constructed expected bytes; truncation and overflow are refused.
- Given a signature-only probe, then DXV is never positively identified.

## Independent packet-copy test

`EncoderOracleTests.CelestialDxvPacketCopyMatchesNihavPictures` is opt-in: set `NA_GAME_TOOL` to the built NihAV executable and `DXV_SAMPLES` to a directory of original `.dxv` files. It compares original and remuxed file bytes, then uses NihAV and FFmpeg to compare the resulting RGB24 pictures. The sample linked above can be placed in `DXV_SAMPLES`; do not commit game assets. Missing tools or samples are inconclusive, not success. This checks packet-copy interoperability, not local picture decoding.

## Outstanding verification

Retrieve the linked original intro and inspect the NihAV reader to settle the exact RLE semantics. Compare RGB24 frames against `na_game_tool -f dxv input.dxv output.avi`. Verify packet copy against the original and the oracle. Add a decoder and Viewer playback/conversion coverage after establishing palette layout. The synthetic framing cases are not independent oracle evidence.

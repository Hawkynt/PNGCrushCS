# Castles II greyscale video (.M)

## Wire format and evidence

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Castles_II_video), [reverse-engineering report, April 2025](https://codecs.multimedia.cx/2025/04/na_game_tool-new-season-start/), [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0, comparison only; not a source of copied code).

The 16-byte header contains the ten ASCII bytes BYON PIZZA, then a 16-bit height, a 16-bit width and two undocumented bytes. Frames follow as a 16-bit length and a coded payload. The documented picture coding uses 2x2 tiles: 0–63 starts a four-value literal, 64–127 fills a tile with the low six bits, and 128–255 skips the low seven bits' worth of tiles. The six-bit intensity is inverted (zero white, 63 black). No audio, index, timestamps, frame count or descriptive metadata is documented.

## Supported provisional packet profile

The sources do not explicitly state byte order or whether lengths include the prefix. For the constructed fixture profile, use little-endian words and payload-only lengths; this is a hypothesis pending a real file or independent decoder check. Preserve the two unknown bytes verbatim as container-private stream data, never interpret them as a frame rate. The stream is video index zero, textual codec ID byon-m (local tag BYON), with unknown timing. Packet boundaries are exposed lazily; timestamps are left unset. A key-frame flag is set conservatively only for an even-sized picture whose entire 2x2 tile grid is covered by complete literal/fill opcodes, with no positive skip. Zero-length skips do not depend on prior pixels. Odd geometry, incomplete/overlong tile coverage, out-of-range literal values and dependent packets remain opaque and are not marked as key frames. Picture decoding and fresh picture encoding are not part of this provisional transport implementation.

A packet-copy writer accepts exactly that stream, including its original two private bytes, and writes the same framing. It refuses extra streams, other codecs, explicit timing and packet metadata that the format cannot express. It is not a game-targeted picture encoder. The writer is not independently verified.

## Observable behaviour

- Given a signature and complete header, when opening it, then report dimensions, codec and preserved unknown bytes.
- Given consecutive length-prefixed frames, when enumerating, then return their exact payloads in order and no other stream.
- Given a complete frame followed by a truncated prefix or payload, when enumerating, then return the complete frame before raising InvalidDataException.
- Given a bad signature or zero dimensions, when opening, then refuse it.
- Given a complete intra packet and then a skip-dependent packet, when enumerating, then mark only the intra packet as independent.
- Given malformed tile data in an otherwise complete packet, when enumerating, then preserve its bytes but do not claim independent decoding.
- Given a demuxed fixture, when packet-copy muxing, then reproduce all bytes.
- Given an extra stream, wrong codec, missing header bytes or a packet exceeding the 16-bit size, when muxing, then refuse rather than silently dropping data.

## Unverified

No redistributable real sample was located. The NihAV archive could not be retrieved here, and its executable has not been run. Verify byte order, length semantics, timing, tile order and palette expansion against original game media and na_game_tool before treating this profile as conformance-tested. An optional external test accepts the `NA_GAME_TOOL` executable path and uses FFmpeg to check two uniform frames plus a skip-dependent repeat from a constructed film; it checks frame count and grayscale endpoints, not an exact palette mapping. Keep the missing-format tracking item until that evidence and picture/viewer integration exist.

## Running the external checks

Set `NA_GAME_TOOL` to the independently built na_game_tool executable and `FFMPEG` to FFmpeg if it is not on PATH. Set `CASTLES_M_SAMPLE` to a legally obtained original .M file. Run the tests matching CastlesMFixtureIsReadableByNihav and CastlesMOriginalSampleRoundTripsThroughNihav. The latter requires exactly one signature claim, compares declared dimensions and packet count with the oracle's output, reproduces the input byte for byte, and compares the oracle's RGB24 output from original and remuxed files. It also checks that a cut inside the last nonempty packet exposes the preceding packets unchanged before reporting truncation. No game assets are redistributed.

If a real sample rejects the provisional framing, correct the specification and packet reader/writer together rather than accepting a self-round-trip as evidence. The two public NihAV library mirrors inspected did not contain the separate game tool implementation; the published 0.6.0 and 0.4.0 archives were inaccessible. The two source reports establish the tile opcode ranges and intensity endpoints but not the exact pixel traversal or intermediate palette values.

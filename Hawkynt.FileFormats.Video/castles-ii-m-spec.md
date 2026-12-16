# Castles II greyscale video (.M)

## Wire format and evidence

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Castles_II_video), [reverse-engineering report, April 2025](https://codecs.multimedia.cx/2025/04/), [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0, comparison only; not a source of copied code).

The 16-byte header contains the ten ASCII bytes BYON PIZZA, then a 16-bit height, a 16-bit width and two undocumented bytes. Frames follow as a 16-bit length and a coded payload. The documented picture coding uses 2x2 tiles: 0–63 starts a four-value literal, 64–127 fills a tile with the low six bits, and 128–255 skips the low seven bits' worth of tiles. The six-bit intensity is inverted (zero white, 63 black). No audio, index, timestamps, frame count or descriptive metadata is documented.

## Supported provisional packet profile

The sources do not explicitly state byte order or whether lengths include the prefix. For the constructed fixture profile, use little-endian words and payload-only lengths; this is a hypothesis pending a real file or independent decoder check. Preserve the two unknown bytes verbatim as container-private stream data, never interpret them as a frame rate. The stream is video index zero, textual codec ID byon-m (local tag BYON), with unknown timing. Packet boundaries are exposed lazily; timestamps and key-frame flags are not invented. Picture decoding and fresh picture encoding are not part of this provisional transport implementation.

A packet-copy writer accepts exactly that stream, including its original two private bytes, and writes the same framing. It refuses extra streams, other codecs, explicit timing and packet metadata that the format cannot express. It is not a game-targeted picture encoder. The writer is not independently verified.

## Observable behaviour

- Given a signature and complete header, when opening it, then report dimensions, codec and preserved unknown bytes.
- Given consecutive length-prefixed frames, when enumerating, then return their exact payloads in order and no other stream.
- Given a complete frame followed by a truncated prefix or payload, when enumerating, then return the complete frame before raising InvalidDataException.
- Given a bad signature or zero dimensions, when opening, then refuse it.
- Given a demuxed fixture, when packet-copy muxing, then reproduce all bytes.
- Given an extra stream, wrong codec, missing header bytes or a packet exceeding the 16-bit size, when muxing, then refuse rather than silently dropping data.

## Unverified

No redistributable real sample was located. The NihAV archive could not be retrieved here, and its executable has not been run. Verify byte order, length semantics, timing, tile order and palette expansion against original game media and na_game_tool before treating this profile as conformance-tested. Keep the missing-format tracking item until that evidence and picture/viewer integration exist.

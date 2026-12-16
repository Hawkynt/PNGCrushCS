# Castles II greyscale video (.M)

## Wire format and evidence

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Castles_II_video), [Kostya Shishkov's reverse-engineering report, 6 April 2025](https://codecs.multimedia.cx/2025/04/na_game_tool-new-season-start/), [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0; specification and oracle only, no source code reused).

The 16-byte header contains the ten ASCII bytes `BYON PIZZA`, a 16-bit height, a 16-bit width and two undocumented bytes. Frames follow as a 16-bit size and a coded payload. The documented frame coding is a sequence of 2x2 tiles:

- `0x00..0x3f`: the opcode is the first pixel's six-bit value; the next three bytes are the other pixels' six-bit values.
- `0x40..0x7f`: fill all four pixels with the opcode's low six bits.
- `0x80..0xff`: leave the next zero to 127 tiles unchanged from the previous frame.

The six-bit samples are inverted: zero is white and 63 is black. The format has no documented audio, index, timestamps, frame count, palette block or descriptive metadata.

## Implementation profile and explicit hypotheses

The published description does not specify byte order, whether a frame size includes its two-byte prefix, tile traversal order, or how six-bit samples are expanded to eight-bit RGB. The implementation uses little-endian header words and payload-only frame lengths (the working profile for the DOS/x86 game), raster-order 2x2 tiles, and standard six-to-eight-bit bit replication followed by inversion. These are hypotheses, not facts established by the published description. The two unknown header bytes are preserved; newly created fixtures write zero there.

The demuxer exposes each frame payload as one packet on video stream zero, codec ID `byon-m` (the package uses `BYON` as its codec-routing tag), with no invented frame rate, time base, frame count, timestamps or duration. It marks a packet as a key frame only when valid commands cover the complete tile grid without a positive skip. Malformed packets remain opaque at demux time and fail when decoded.

The decoder expands the 64 inverted grayscale values to `Gray8` and carries skipped tiles forward from the previous decoded picture. A positive skip in the first frame is invalid. Dimensions must be positive and even because the picture is entirely tiled in 2x2 blocks.

Writing is intentionally limited because the format is a read-only game playback format. The fixture encoder accepts pictures convertible to `Gray8` whose samples are exactly representable by its 64 shades and emits independent intra frames, using a fill opcode for a uniform tile and a literal opcode otherwise. The container writer packet-copies all frame payloads, including delta frames, for remuxing. The container writer itself is a packet-copy muxer: it preserves inter-frame packets unchanged for remuxing and refuses timing/metadata it cannot store.

## Observable behaviour

- Given a valid signature and complete header, when opening it, then report dimensions, the `byon-m` codec ID and the two preserved unknown header bytes.
- Given consecutive length-prefixed frames, when enumerating, then return their exact payloads in order and no other stream.
- Given a literal tile, when decoding, then use the opcode as the first pixel and the next three bytes as the remaining six-bit pixel values.
- Given a fill tile, when decoding, then expand the low six bits to all four pixels.
- Given a positive skip, when decoding, then retain the corresponding 2x2 pixels from the previous decoded frame.
- Given a positive skip in the first frame, an invalid sample, a truncated literal, a tile count overflow or an incomplete picture, when decoding, then raise `InvalidDataException` without changing the previous reference frame.
- Given a truncated frame prefix or payload, when enumerating, then return all complete preceding frames before raising `InvalidDataException`.
- Given a bad signature, zero/odd dimensions or an incomplete header, when opening, then refuse it.
- Given a representable `Gray8` picture, when encoding, then emit a complete independent intra packet that decodes to the same samples.
- Given original intra and delta packets, when packet-copy muxing, then preserve every payload byte, including inter-frame skips.
- Given a non-representable grayscale value or odd geometry, when encoding, then refuse rather than silently quantising.
- Given original intra and delta packets, when packet-copy muxing, then preserve every payload byte, including inter-frame skips.
- Given timestamps or unsupported metadata, when muxing, then refuse rather than silently dropping data. The fixture encoder drops input timestamps because the format has no timestamp field.

## Verification status

Synthetic unit tests cover all three opcodes, tile placement, previous-frame skips, malformed packets, exact 64-level grayscale round-trips, stream registration and intra-only fixture writing. Optional external tests use `NA_GAME_TOOL` and FFmpeg; set `NA_GAME_TOOL` to the independently built executable and `CASTLES_M_SAMPLE` to a legally obtained original file to run real-sample comparisons. No commercial game assets are committed.

The na_game_tool 0.4.0 release notes identify Castles 2 support, and 0.6.0 retains the tool, but the release archive could not be retrieved in this environment and no real `.M` sample was available. Therefore byte order, frame-size semantics, raster tile order, grayscale expansion and end-to-end conformance remain unverified. Keep issue #1208 and its missing-format entry open until the external tests pass on real media and the viewer path is verified.

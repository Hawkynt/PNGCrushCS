# Ascon SKS (Patrician II) — SK10 container

## Evidence and scope

[MultimediaWiki: Ascorn SKS](https://wiki.multimedia.cx/index.php/Ascorn_SKS) describes an indexed sequence of independent JFIF pictures. [NihAV's author](https://codecs.multimedia.cx/2025/12/these-weeks-in-na_game_tool/) additionally identifies reversed chroma planes. The [NihAV Game Tool](https://nihav.org/game_tool.html) (GPL-3.0, issue #1196) is the intended independent decoder oracle; its 0.6.0 source (rung 2, oracle only) confirms the layout: little-endian fields, absolute offsets, a total-size field that is at least the end of the last picture, and the CD CD CD CD padding. No compatible SKS demuxer was found in the FFmpeg formats documentation. The binary layout below is independently specified from the public description (sourcing rung 4; rung 2 oracle planned, not executed). No external implementation code is reused.

## Layout

| Offset | Size | Meaning |
| --- | ---: | --- |
| 0 | 4 | ASCII `SK10` |
| 4 | 4 | Width |
| 8 | 4 | Height |
| 12 | 4 | Frame rate (frames per second) |
| 16 | 4 | Frame count N |
| 20 | 12 | Undocumented bytes; do not interpret as audio or palette |
| 32 | 8 × N | Frame index: offset and length, four bytes each |
| 32 + 8 × N | 4 | Total size field |
| 36 + 8 × N | 4 | Padding, CD CD CD CD in the original files (na_game_tool refuses anything else) |
| By index | variable | One JPEG-coded picture per entry |

The documentation does not specify byte order, offset origin or precisely what the total size measures. The constructed fixtures exercise unsigned little-endian fields and absolute file offsets (the Windows/x86 interpretation); these choices are not yet independently verified. Reading uses the index and actual file bounds rather than the undocumented total-size semantics. No audio, palette update, subtitle or ancillary stream is defined by the available description.

## Observable behavior

- Given an SK10 header and a complete index, when opened, expose one video stream, its geometry, integer frame rate, declared count and time base 1/frame rate. Use codec identity `sks` rather than ordinary MJPEG, because the chroma ordering differs.
- Given indexed independent pictures, when demuxed, return the original byte windows in index order, with PTS/DTS equal to the zero-based frame number, duration one and key-frame flags set. Indexed access can retrieve any frame without walking previous payloads.
- Given a damaged header/index, reject it with a named data error; given a truncated indexed payload, return earlier intact packets and report the damaged entry when reached. Do not allocate based on the untrusted count.
- Given an unrelated magic, do not claim it. Given a stream index other than zero, the filtered walk is empty.
- Given SKS-native packets, the limited packet-copy writer emits the documented header/index and contiguous payloads, with the total-size field set to the resulting file length, reserved fields zero and the index padding CD CD CD CD for new fixtures. Reserved header bytes (12), original total-size field (4) and index padding (4) from the demuxer are carried as a 20-byte opaque stream container-private value. The reserved bytes and padding are preserved. If the original total-size field cannot be reproduced by this canonical packing, refuse the remux rather than silently reinterpret it. The writer is a fixture/native-packet muxer, not a game-verified encoder: no generic MJPEG-to-SKS conversion, non-video streams, fractional rates, nonsequential timestamps, or unsupported metadata are accepted.
- Given a JPEG packet with three components, decode through the existing managed JPEG pipeline, but exchange the second and third component planes before YCbCr-to-RGB conversion (not after clipping to RGB). Grayscale is unchanged; other component counts are refused. Native codec routing keeps these packets distinct from ordinary MJPEG. Synthetic asymmetric-color pictures check the chroma ordering, but real-file RGB comparison remains outstanding.

## Validation still required

Obtain game/demo SKS samples and run `na_game_tool -f sks input.sks output.avi`. Verify byte order, offsets, total-size convention, frame timing, decoded chroma and RGB output. Confirm whether any undocumented metadata exists; palette/audio cases in issue #1196 have no representation in the available layout. Check the fixture writer against the oracle before claiming game compatibility. Synthetic fixtures are not oracle evidence.

The optional `EncoderOracleTests.SksNativePacketFixtureDecodesInNihav` test uses `NA_GAME_TOOL` (the path to the executable) and FFmpeg. Set `SKS_SAMPLE_DIR` to a directory of original SKS files to additionally run `SksRealSamplesDecodeEveryPictureInNihav`. It checks each file's declared geometry, frame rate and frame count, and compares every decoded RGB24 picture against the oracle without silently resizing pictures. Both tests are inconclusive when the required tools or corpus are unavailable; they are not claims of successful conformance.

Potential sample acquisition: the [Patrician III Steam depot listing](https://steamdb.info/depot/33571/) identifies original files under `Videos/`, including a small `schatz.sks` candidate. The listing is not the sample corpus itself; no file bytes have been inspected or compared. Use legally obtained game assets locally rather than redistributing them.

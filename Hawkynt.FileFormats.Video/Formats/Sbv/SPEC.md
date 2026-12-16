# Gunmetal SBV (SBV0)

## Evidence and scope

- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Gunmetal_SBV) describes the header and independent wavelet pictures.
- [Reverse-engineering notes](https://codecs.multimedia.cx/2026/08/sbv-an-unusual-game-codec/) confirm frame timestamps and starting offsets.
- [TrID header dump](https://file-extension.net/seeker/file_extension_sbv) shows `53 42 56 30 40 01 00 00 A0 00 00 00`: dimensions 320 × 160 in little-endian order. [TrID index](https://mark0.net/soft-trid-deflist-s.html) lists 18 scanned files.
- [NihAV game tool 0.6.0](https://nihav.org/game_tool.html) is the intended independent decoder, GPL-3.0 per issue #1276. Its archive was unavailable during investigation; no implementation code was reused. No compatible FFmpeg demuxer was found.
- [Gunmetal demos](https://dosgames.com/game/gunmetal) are candidate sample sources, not yet inspected.

## Container contract

The signature is ASCII SBV0 at offset zero. The fixed prefix is 16 bytes: signature, width, height, frame count (32-bit little-endian integers). An index follows, with eight bytes per entry: 32-bit display time in milliseconds and 32-bit frame start offset. The implementation uses little-endian index fields, absolute offsets, and the next offset (or EOF for the last frame) as the exclusive packet end; these details still need confirmation against a complete sample or oracle.

A single video stream has codec ID `sbv` (package tag `SBV0`), time base 1/1000, no declared fixed frame rate, and the stated dimensions/count. Each frame is independently coded, so PTS equals DTS and every packet is a key frame. No final duration is stated. The reader slices opaque compressed data rather than parsing the wavelet coefficients. No audio, palette, subtitle or auxiliary stream is described. There is no raw pixel mode described.

Reject zero dimensions/count, a truncated table, offsets overlapping the table, non-increasing offsets or decreasing display times. Report a frame that extends beyond the available bytes during lazy iteration, retaining prior complete packets. An incomplete final payload that still has at least one byte cannot be detected from the container alone: the final size is implicit, and only the codec can detect that case. These are conservative implementation rules, not claims about undocumented variants.

Packet-copy muxing is separate from encoding: the writer accepts only a single SBV video stream with millisecond timestamps, independent nonempty packets, representable dimensions, offsets and timestamps. It emits a contiguous index and copies compressed packet bytes unchanged. Descriptive metadata, explicit packet durations and separate private data have no documented storage and are refused by name. No raw image encoding or arbitrary codec conversion is claimed; the game is a playback format. Oracle verification of the writer is outstanding.

## Observable behavior

- Given a constructed three-frame indexed stream, when demuxed, then geometry, exact millisecond timestamps, key flags and payload slices match the index.
- Given those packets, when muxed and demuxed, then timestamps and payloads are unchanged.
- Given a malformed table or a non-increasing offset, when parsed/walked, then a controlled data error is reported without allocating from the untrusted count.
- Given an index pointing beyond EOF, when walking, then preceding complete packets are returned and the damaged frame is refused.
- Given a flipped signature byte, when probed, then it is not claimed.
- Given an audio stream or a non-SBV codec, when muxing, then it is refused by name.

The index also exposes direct random access via `ReadPacketAt`. It validates the target entry and its immediate neighbors, without decoding earlier frames.

An opt-in `EncoderOracleTests.GunmetalSbvRemuxPreservesAllOraclePictures` test reads a real clip named by the `SBV_SAMPLE` environment variable. It invokes `NIHAV_GAME_TOOL` (or `na_game_tool` on PATH) for original and remuxed clips, then compares their AVI outputs as RGB24 using the existing FFmpeg test helper. The test is inconclusive without the required sample/tools; it does not verify a decoder in this library.

## Wavelet picture boundary (not implemented)

The published description identifies the following codec requirements, distinct from container framing:

- Independent pictures use three planes with 4:2:0 chroma sampling, and three wavelet levels per plane.
- The coarsest coefficients are byte samples normalized to a range declared by two 32-bit values. The remaining levels use 4×4 or 8×8 coefficient blocks, zero runs and variable-width quantized nonzero coefficients; the inverse transform is the conventional 5/3 lifting transform.
- Reconstruction uses a Y-like plane with two color differences. In the published fixed-point reconstruction, red is (Y + Cr + 8) >> 4, green is (Y - Cr - Cb + 8) >> 4, and blue is (Y + Cb + 8) >> 4.

Neither public description specifies the complete codeword grammar, sign representation, range reconstruction arithmetic, block/subband ordering and padding rules, or all edge handling. Those must be established from the reference tool and real samples before registering a decoder. The container's synthetic test payloads do not establish any of these details. The NihAV 0.6.0 archive download was retried and remained unavailable. The viewer must refuse picture playback cleanly while the codec is unregistered; a test documents that interim behavior, not end-to-end playback support.

## Remaining verification

Confirm offset origin, integer interpretation, timestamp semantics, final-frame extent and wavelet bit syntax using a real file and NihAV. Test decoded RGB and viewer playback/convert once a decoder exists. Palette/audio tests are not applicable to the documented single-video-stream layout; do not invent tracks. No captured oracle results yet.

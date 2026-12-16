# Digital Integration Q3 container contract

Scope: issue #1239, packet demux and packet-copy mux, not the picture codec.

## Evidence

[MultimediaWiki Q3](https://wiki.multimedia.cx/index.php/Digital_Integration_Q3) describes the ANIM header and frame modes. [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html) lists Q3 as supported; its GPL-3.0 source archive was not accessible for inspection. No compatible implementation or redistributable standalone sample was found. Rung 4 documentation; no external implementation code reused.

The [Hind Steam depot manifest](https://steamdb.info/depot/2577401/) lists 28 Q3 assets (169 MiB); owners can use an installed copy as the corpus without redistributing the media. A [public playable demo](https://www.dosgamesarchive.com/download/hind-the-russian-combat-helicopter-simulation/) is also available, but its Q3 contents have not been established.

## Wire layout

The header has 12 bytes: ASCII ANIM, 16-bit frame count, width, height and an uninterpreted 16-bit word. Preserve the final two bytes as container private data. Frame records have a flags octet followed by a 32-bit length and coded bytes. For the initial implementation, multibyte values are interpreted little-endian and length counts bytes following the five-byte prefix; these details are provisional pending a real sample or NihAV comparison.

A packet retains the flags, length and entire coded payload byte for byte, including any explicit palette length and palette data. The documented frame modes are raw with palette (bit 0), 8x8 tiles (bit 4) and masked updates (bit 1), with optional explicit palette length (bit 5). Tiled opcodes and palette entries belong to the codec, not the container. Raw frames with a full palette are independently decodable; all other frames are conservatively not marked key frames. The documented header has no rate, audio, subtitles or index; do not invent any. PTS/DTS are frame ordinals, not seconds; time base and rate are unknown.

The reader validates the header and walks exactly the declared number of frame records lazily, rejecting incomplete prefixes, oversized lengths and trailing bytes with InvalidDataException. Earlier complete packets remain available. Dimensions must be positive. The writer accepts only a single Q3 stream at index zero and complete Q3 frame records, retains the unknown header bytes, updates the count and refuses timing/metadata it cannot represent. No new picture encoder or decoder is supplied.

## Observable behavior

- Given a synthetic ANIM movie with a raw palette frame and tiled/masked updates, when demuxed, then each coded record is returned unchanged in order, and dimensions, count and unknown header bytes survive.
- Given those packets, when remuxed, then the original bytes are reconstructed.
- Given a cut or oversized length in a later frame, when walked, then earlier packets remain available and the damaged record is rejected.
- Given a flipped signature, a FORM ANIM file or a LucasArts SMUSH movie (ANIM followed by an AHDR chunk at offset 8), when probed, then Q3 is not claimed.
- Given an extra stream or foreign codec, when muxed, then it is refused rather than silently discarded.

- Given a directory of original Q3 files, when remuxed, then each file is detected as Q3, all declared frame records are consumed, and the original bytes are reconstructed exactly. A flipped signature must not be detected as Q3.
- Given a raw frame with an explicit full palette after the first frame, when demuxed, then the palette and record are preserved and that frame is independently decodable; a partial palette must not imply a key frame.

## Verification limits

Synthetic fixtures are not oracle evidence. Verify size accounting, byte order, raw palette representation, timing, frame boundaries and actual extensions with NihAV or original Hind media before marking this format complete. No audio or separate palette chunks are documented; do not synthesize them. Viewer playback/conversion needs a Q3 picture codec. No index or independently verifiable picture output is claimed. Set `Q3_SAMPLE_DIR` to the directory of a legally obtained Hind installation to run the opt-in corpus test; set `NA_GAME_TOOL` and `FFMPEG` for the separate synthetic writer oracle test. The tests do not download game assets.

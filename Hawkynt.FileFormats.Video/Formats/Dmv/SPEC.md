# Brainstorm Technology DMV container (#1205)

Sources: [MultimediaWiki DMV](https://wiki.multimedia.cx/index.php/DMV), [reverse-engineering notes, 2025-11-14](https://codecs.multimedia.cx/2025/11/some-words-about-dmv-format/), [NihAV Game Tool](https://nihav.org/game_tool.html) (GPL-3.0, oracle only).

## Wire layout

There is no global header, magic, index or explicit stream description. Each 43,797-byte (0xAB15) block holds a pair of pictures and the corresponding audio. Offsets below are relative to the block.

| Offset | Length | Contents |
| --- | ---: | --- |
| 0 | 4 | Two 16-bit lengths: pixel data and compressed tile indices |
| 4 | 759 | 253 RGB palette entries (VGA) |
| 763 | variable | Pixel data, then LZ77-coded tile indices, then unused space |
| 0x9D4D | 3528 | Audio region |

The two pictures share 2×2×2 tiles and must travel as a single coded unit, with their palette. The entire video region (0x9D4D bytes) is retained, including the original unused bytes. Audio is retained as a separate opaque region; its precise sample representation, dimensions and playback rate are not established by the available documentation. Do not invent these fields, byte order, or a PCM tag. Codec IDs are `dmv` and `dmv-audio` (the latter a local opaque label); neither is a stored FourCC. A video packet represents two pictures, but no wall-clock timestamp or duration is asserted until the reference timing is recovered.

Only .dmv is registered: the documented .mov alias is shared with unrelated formats. Signature probing makes no positive claim, including for a complete block; select DMV explicitly or by extension fallback. Flipping the first byte is not a signature test. Arbitrary bytes of the correct length cannot be reliably distinguished from DMV by the published framing alone.

## Observable behaviour

- Given two complete blocks, when walking packets, then video and audio alternate in storage order, the two pictures and palette remain together, and no bytes are lost. Walking twice gives the same bytes.
- Given a complete block followed by a partial block, when walking packets, then both packets of the complete block are available before a controlled InvalidDataException; neither region of the incomplete block is emitted.
- Given a matching pair of opaque streams and alternating regions of the exact sizes, when remuxing, then the original bytes are reproduced exactly, including unused space.
- Given an unknown stream, wrong size, wrong order, empty output or unfinished pair, when writing, then the writer refuses rather than silently dropping bytes.
- Given a header without a magic signature, when probing, then DMV does not claim it.

## Limits and evidence

This is container framing, not a decoder or a new-file encoder. Packet-copy is allowed; arbitrary picture encoding and playback are not. Inner length validation, palette/tile decoding, independent key-frame confirmation, dimensions, frame/sample rates, PCM interpretation, real-sample validation and an independently accepted intra fixture remain outstanding. The issue's reference archive could not be retrieved through the available access paths. No compatible implementation or publicly downloadable sample was located. Synthetic framing fixtures establish the partition, not conformance of compressed video or audio. Do not mark the issue complete until the reference data is recovered and the required comparisons are performed.

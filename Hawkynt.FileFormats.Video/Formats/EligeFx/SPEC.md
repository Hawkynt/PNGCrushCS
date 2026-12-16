# Elige Tu Muerte FX — packet framing

## Evidence and scope

- [MultimediaWiki format description](https://wiki.multimedia.cx/index.php/Elige_Tu_Muerte_FX).
- [NihAV game tool 0.6.0](https://nihav.org/game_tool.html), GPL-3.0, format `fx`: intended independent decoder, not a source of copied code.
- [PCMania CD38 corpus](https://discmaster.textfiles.com/browse/12498/PCMania%20CD38_1.iso/anima/muere): fourteen original files; [6.mov](https://discmaster.textfiles.com/view/12498/PCMania%20CD38_1.iso/anima/muere/6.mov) is catalogued as 320×200 at 10 fps with one frame.

The binary originals and the oracle archive were not retrievable. The subset below is a provisional framing contract based on the published description, not verified interoperability.

## Header

32 bytes: ASCII FX, horizontal and vertical offsets (two bytes each), width and height (two bytes each), six opaque bytes, four-byte file size, twelve opaque bytes. The provisional DOS layout interprets multibyte integers as little-endian and the file size as the total byte length. Positive dimensions are required. Preserve the entire header as container-private stream data, including the unknown bytes and offsets; rewrite the length at mux time. A declared length greater than available data is a truncation, reported after complete packets have been enumerated. A smaller declared length is refused rather than silently dropping a suffix.

One indexed 8-bit video stream, codec ID fx (local tag `fx  `). No audio, index, timestamps, or frame count is documented. Report unknown time base/rate instead of treating the catalogue's playback rate as a stored value. Do not claim random access or key frames.

## Packet grammar (provisional subset)

Frames are sequences of RLE operations ending in 00, including that byte in the packet. A lone 00 is a legal empty frame. The parser advances through operands, never searches for a zero byte inside literal data.

| Opcode | Bytes following opcode |
| --- | --- |
| 01/02/03 | 8-bit count minus one, then count literals / one run value / no operand respectively |
| 11/12/13 | 16-bit count minus one, then count literals / one run value / no operand respectively |
| 20–23, 25 | none (plane selection) |
| 30 | start and inclusive end palette index, then three VGA component bytes per entry; only at frame start |
| 40–7F | low six bits plus one literal bytes |
| 80–BF | one run value |
| C0–FF | none (skip) |

Opcode 24 introduces an update mask. Its length codes overlap normal opcodes, including the frame terminator. The source does not establish how to leave mask mode; refuse it by name rather than invent a packet boundary. Other undefined commands and truncated operands are errors. Packet extraction does not expand pixels or validate a plane's decoded extent.

## Observable behaviour

- Given a valid header and two ordinary frames, when enumerated, then return one stream and two exact opaque packets in order, even when operands contain zeros.
- Given a palette change or an empty frame, when enumerated, then keep it with its frame, without interpreting pixel data.
- Given a cut operand or missing terminator, when enumerated, then deliver earlier complete frames and throw InvalidDataException at the damaged frame.
- Given an update mask, when enumerated, then report NotSupportedException naming the mask.
- Given packets and their original stream header, when remuxed, then reproduce all header and packet bytes with a corrected file length. Reject extra streams, other codecs, malformed packet framing and explicit timing/key-frame flags, which cannot be stored.
- Given a different signature, when probed, then do not claim the file.

The packet writer is a fixture/remux tool, not a pixel encoder. Synthetic headers use zero for unspecified fields, which is not yet oracle-verified. No decoder or encoder for the RLE pictures is claimed. Real-file frame boundaries, mask syntax, exact palette semantics, timing, unknown header fields and viewer playback/conversion remain open. No external oracle claim is made.

## Running the independent check

Set `NIHAV_GAME_TOOL` to the built na_game_tool 0.6.0 executable and make FFmpeg available. `EncoderOracleTests.EligeFxFixture_IsReadableByNihav` writes one synthetic common-plane frame, asks NihAV to convert it to AVI and checks the resulting RGB24 picture. This is a proposed test vector, not captured oracle output; the check has not yet been executed.

Set `ELIGE_FX_SAMPLES` to the extracted original `anima/muere` directory as well. `EligeFxOracleTests` enumerates all fourteen named corpus files, checks signature and stream dimensions against NihAV's AVI output, compares its actual frame count with the packet count, requires byte-identical remuxing and compares the oracle's RGB24 output before and after remux. It also checks truncation within a frame. A mask-bearing file is intentionally a test failure, not a skipped sample. These opt-in checks have not been run, and do not yet test our own picture decoder.

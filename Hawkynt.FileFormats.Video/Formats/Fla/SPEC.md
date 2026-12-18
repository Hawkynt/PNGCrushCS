# Little Big Adventure FLA

## Evidence and scope

Rung 2: independently implement the wire format from the original [Adeline engine header](https://github.com/2point21/lba1-classic/blob/main/SOURCES/FLA.H), [playback](https://github.com/2point21/lba1-classic/blob/main/SOURCES/PLAYFLA.C) (GPL-2.0) and [ScummVM TwinE playback](https://github.com/scummvm/scummvm/blob/master/engines/twine/movies.cpp) (GPL-3.0-or-later). Neither licence permits incorporating implementation code in this LGPL package. No compatible implementation or complete published specification was located. [NihAV game tool](https://nihav.org/game_tool.html) is the independent oracle for the encoder. Retail assets are not included with the engine; the [official engine documentation](https://lba-classic-doc.readthedocs.io/en/latest/) explicitly excludes redistribution of game data. Fixtures are constructed, not oracle captures.

## Wire layout

All multi-byte numbers are little endian. The five-byte signature is ASCII V1., one decimal digit, NUL. The documented playback version is V1.3; other digits are identified but refused because their layouts are unverified.

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 5 | version |
| 5 | 1 | alignment |
| 6 | 4 | frame count |
| 10 | 1 | nominal frames per second |
| 11 | 1 | alignment |
| 12 | 2 | width |
| 14 | 2 | height |
| 16 | 2 | sample reference count |
| 18 | 2 | first-frame offset field (original playback reads sequentially) |
| 20 | 4 × count | sample ID and repeat count, each 16-bit |

A frame has a six-byte prefix: one-byte opcode count, one alignment byte, then a 32-bit payload length excluding the prefix. Each opcode in the payload is a one-byte type, one alignment byte and a 16-bit payload length excluding its four-byte header. Preserve alignment bytes and any frame-local tail as recorded. The next frame begins immediately after the declared frame payload. There is no random-access index. Unknown opcode bodies are opaque.

| Opcode | Meaning |
| --- | --- |
| 1 | palette: u16 count, u16 starting index, count RGB triples |
| 2 | game info (music and fade control) |
| 3 | play external sample |
| 4 | sample balance/volume |
| 5 | stop sample |
| 6 | line delta |
| 7 | black frame |
| 8 | byte-run intra frame |
| 9, 16 | copy frame (legacy FLI opcode also accepted by engine) |

Sound is not PCM embedded in FLA: sample IDs refer to FLASAMP.HQR; music and fades are game-engine events. Keep those opcodes in their original frame packet. No separate PCM stream is fabricated.

## Container contract

One 8-bit indexed video stream, codec tag "fla " and textual ID "fla". The stream container-private bytes are the complete original file header and sample table. Each packet contains the opcode payload; its two private bytes retain the count and alignment. PTS and DTS are the zero-based frame number, duration one tick, time base 1 / nominal fps. Mark a packet independently seekable when all 256 palette entries are supplied (possibly across several updates) and the packet contains a black/raw reset or byte-run operation that overwrites every pixel. A later delta can rely on that reset; earlier delta operations do not invalidate a later full reset. Short byte-run rows retain previous pixels and alone are not a reset. Game-control events do not change picture independence; unknown opcodes prevent a key flag. A malformed byte-run is refused at packet walk rather than marked seekable. Picture decoding is a separate codec.

Given a valid file, when demuxed, then each declared frame yields one bounded packet in order, even a frame with no opcodes. Given a truncated frame, when walked, then preceding complete frames remain available and the broken frame raises InvalidDataException. Given unknown opcode bodies, when remuxed, then they and their alignment bytes remain unchanged.

The writer accepts packet copy and the output of the encoder; a new header can be generated for an existing FLA-coded stream without sample declarations. Require sequential timestamps, supported geometry and integral cadence, and validate every packet's opcode boundaries. Recompute the frame count; preserve source header fields and sample declarations. No PCM embedding, engine fade/music rendering, or other V1.x layouts are claimed. Reject extra streams and non-FLA codecs by name. Bytes after the declared last frame are not defined by the sources and are refused rather than silently discarded.

Oracle command: `na_game_tool -f fla input.fla output.avi`. Real-sample and independent picture/PCM comparison remain outstanding. The optional encoder-oracle test uses a constructed full palette and byte-run frame followed by a palette change and line delta; set NIHAV_GAME_TOOL to the na_game_tool 0.6.0 executable and install ffmpeg. A viewer test covers opening, backwards stepping, hold frames, FLA packet-copy save and AVI conversion; it is not retail sample verification. Constructed packet tests are not external verification.

## Indexed picture decoding

The original [pixel routines](https://github.com/2point21/lba1-classic/blob/main/SOURCES/ADFLI_A.ASM) establish a 320-pixel stride and 200 rows for raw and black frames. Decode 320×200 V1.3 indexed movies; refuse other dimensions at decode time rather than reinterpret the stride. Start with zero indices and zero RGB palette; each packet yields a snapshot after all operations, including palette-only and empty frames.

- Palette (1): overwrite the specified contiguous RGB entries, retaining the rest.
- Line delta (6): two u16 fields specify the first row and number of rows. Each row begins with a u8 run count; each run skips a u8 count of pixels, followed by a signed length. Nonnegative lengths copy that many literal indices (zero consumes no indices), negative lengths repeat the next index that many times. Untouched pixels retain their prior value.
- Black (7): reset indices to zero.
- Byte run (8): each row starts with a u8 run count; negative signed lengths copy literals, nonnegative lengths repeat a following byte. A short row leaves the rest of the prior row untouched, as the original routines advance by the fixed stride after each row.
- Raw copy (9, 16): 64,000 indices in row order, as in the original game. A frame's full palette plus a fully independent image reset permits a key flag. A short intra row cannot be considered a reset.
- Sound and game info opcodes 2–5 are preserved by demux/remux but do not modify the decoded pixel/palette state. Engine effects (fades/music) and external sample rendering are not modeled. Unknown opcodes are refused by name at decode time.

All runs are checked against the row boundary and source body before reading or writing. An invalid opcode, truncated run or delta exceeding the canvas is a format error. The codec returns independent palette/index snapshots, with RGB expansion left to the existing image pipeline. Tests use independently constructed opcode data; no real-file pixel match is claimed.

## Picture encoder

Rung 2: written from PLAYFLA.C and ADFLI_A.ASM (GPL-2.0) as a specification, verified with NihAV's FLA decoder (GPL-3.0) as the oracle; no code copied.

`FlaVideoEncoder` writes 320×200 V1.3 movies at round(fps) frames a second (1..255, default 12). Input may be indexed or RGB with at most 256 colours. Palettes are eight-bit and kept exactly. The engine sends only one palette range per frame to the DAC (GestionPalette uses the last opcode's start and count). The encoder therefore emits at most one palette opcode per frame, covering the range from the first to the last changed entry, with all 256 entries in the first frame. The engine draws into a screen it does not clear, so the first frame is always a complete picture. Each frame then takes the smallest of: no picture opcode (unchanged picture), 7 (all zero), 9 (raw), 8 (byte run, every row fully covered) or 6 (line delta from the first to the last changed row, not used in the first frame). Line delta absorbs single unchanged pixels into literals, continues a skip longer than 255 pixels with a one-pixel literal of the unchanged pixel (NihAV refuses an empty literal), and is skipped when a row would need more than 255 packets or the body would exceed 65535 bytes. Not verified: playback in the original engine (no retail assets), sound and game-control opcodes, which the encoder never writes.

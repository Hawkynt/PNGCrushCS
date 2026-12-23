# Lords of the Realm VAS

## Evidence and scope

[MultimediaWiki VAS](https://wiki.multimedia.cx/index.php/VAS) describes the header and the two plane coding methods. [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html) (GPL-3.0) decodes VAS and is the independent oracle; no code is taken from it (rung 2). The layout below was confirmed against the retail Lords of the Realm movies (CAPT, CAST, PORT, INT1, WIN with their .256 palettes, local only). Those movies corrected three assumptions of the earlier read-only reader: plane record sizes include their header, mode 1 frames are raw, and mode 0 movies leave the geometry zero.

No signature exists, so use the extension or the typed reader, not a byte-only magic match.

## Container layout

16-byte header, one absolute 32-bit frame offset per frame, then in mode 1 a 768-byte six-bit palette. Little endian.

| Offset | Field |
| --- | --- |
| 0 | uint16 mode: 0 plane-coded with external palette, 1 raw with embedded palette |
| 2 | uint16 frame count |
| 4 | Four bytes: zero in mode 0, 0x2C in byte 4 of every retail mode-1 movie (meaning unknown, preserved) |
| 8 | uint16 width; 0 together with height 0 means 320×200 (every retail mode-0 movie) |
| 10 | uint16 height |
| 12 | Four bytes, zero in retail files, preserved |
| 16 | Frame offset table |
| 16 + 4 × frame count | Embedded palette, mode 1 only |

Mode 1 (CAST, PORT, INT1: 320×107) frames are exactly width × height bytes of four consecutive VGA planes, with no record headers. Mode 0 frames are four plane records. Each record has a header of u16 coded size (header included), u16 decoded size, fill index 1, fill index 2 and u16 method, followed by size − 8 bytes. The palette of a mode-0 movie is the same-stem `.256` file (768 six-bit bytes). In retail files, frame 1 uses method 0 with real fill colours and later frames use method 1 with zero fills.

Method 0: bytes with the top two bits selecting repeat (count, value), fill 1, fill 2 or literal, and the low six bits holding count − 1. Method 1: u16 operations with bit 15 set meaning XOR the next count bytes with the previous plane, and clear meaning skip; the low 15 bits are the count. Byte i of plane p is pixel 4i + p. Width must be divisible by four.

The single stream has tag `VAS `, the palette (six-bit) as codec private data, and the 16-byte header as container private data. No clock is stored. NihAV plays at 10 fps and the viewer at its unclocked default. A packet is a key frame when it is raw or all four methods are 0.

`VasContainer.ReadSelfContained` (used by the registry and viewer) finds the same-stem .256 and wraps the movie in an envelope (`VAS+.256`, palette, original bytes), so the movie bytes and offsets stay untouched. `WithExternalPalette` does the same for a palette supplied by the caller.

## Writer and encoder

`VasWriter` writes mode 1 when the header in the container private data says so (palette embedded, raw frames of planeSize × 4 bytes). Otherwise it writes mode 0, with zero geometry for 320×200 as in the retail files. `FinishFiles` adds the `.256` companion for mode 0. Packets are checked: plane records must decode to the plane size with method 0 or 1, and the first frame must be intra. Packet copy of every retail movie is byte-identical.

`VasVideoEncoder` accepts widths up to 320 (divisible by four) and heights up to 200, as the engine and NihAV do. It uses one six-bit palette for the whole movie, since there are no mid-stream palettes: colours accumulate into it, and more than 256 are refused. In mode 0, each plane is coded with method 0 when it is smaller or when the frame must be intra; method 0 uses the two most frequent run colours as fills. Otherwise method 1 is used, with XOR runs across gaps of up to two bytes. A frame is intra if all four planes chose method 0. In mode 1, the planes are written raw.

## Observable behavior

- Given a retail movie, when opened with its .256, then geometry, frame count and palette are read, pictures decode, and remuxing is exact.
- Given unknown modes, incomplete header/index/palette, overlapping offsets, records with size under 8, truncated records, inconsistent decoded sizes or unknown methods, then a named exception is raised before any allocation is made from those values.
- Given pictures, when encoded in either mode and muxed, then NihAV and our decoder return the same pixels.
- Given arbitrary bytes, when probed without an extension, then the reader does not claim them.

## Verification

Opt-in: VAS_SAMPLES (folder of retail .VAS and .256 files) together with NA_GAME_TOOL compares our decoding with NihAV (RGB24, every frame), re-encodes every movie in its own mode and checks pixels, header and exact packet copy. NihAV also decodes the encoder's output in both modes. Not verified: playback inside the game executable, the meaning of the unknown header bytes, and timing.

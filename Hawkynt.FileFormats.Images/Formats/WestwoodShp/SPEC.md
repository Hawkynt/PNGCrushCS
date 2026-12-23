# Westwood SHP (`.shp`)

Issue #781. Sprites of Westwood's Command & Conquer (Tiberian Dawn), Sole Survivor, Red Alert,
Tiberian Sun and Red Alert 2. Two unrelated layouts share the extension; both are read, both are
written. Every frame is one image, drawn on the sprite's full canvas with index 0 transparent.

## Provenance

Rung 2 (specification only): the ModdingWiki pages "Westwood SHP Format (TD)", "Westwood SHP Format
(TS)", "Westwood LCW", "Westwood XOR Delta" and "Westwood RLE-Zero" (text under CC BY-SA, read as a
description); OpenRA's `ShpTDLoader.cs` and `ShpTSLoader.cs` (GPL-3.0) read as a description and run
as an oracle. No code was copied or converted.

LCW is shared with the VQA video codec and lives in `FileFormat.Core/WestwoodLcw.cs`; the decoder
there predates this format, the compressor is new and greedy (see that file).

Oracle: OpenRA's two loaders, built locally with a small harness that prints every frame without
OpenRA's trimming. They decoded the hand-built test files embedded in the tests, and 72 retail
SHPs (51 Tiberian Dawn/Red Alert, 21 Tiberian Sun from OpenRA's content packages, kept locally
only) were compared frame by frame with this reader.

## Tiberian Dawn / Red Alert (little-endian)

| Offset | Field |
| --- | --- |
| 0 | `u16 frames` (never 0 in practice; that word tells the layouts apart) |
| 2 | `u16 x`, `u16 y` (ignored by the games) |
| 6 | `u16 width`, `u16 height` |
| 10 | `u16 largest delta` (buffer size hint) |
| 12 | `u16 flags` (bit 0: a 768-byte palette follows the offset table) |
| 14 | `frames + 2` entries of 8 bytes |

An entry is `u24 offset`, `u8 format`, `u24 reference`, `u8 reference format`. The entry after the
frames holds the file length (when a loop frame is stored, the one after that does); the last is
zero. Formats:

- `0x80` LCW: the frame, `width × height` bytes, LCW-compressed.
- `0x40` XOR LCW: XOR delta applied to the LCW frame whose offset is the reference.
- `0x20` XOR previous: XOR delta applied to the frame before.

XOR delta ("format40"): `0x00 n v` XOR n bytes with v; `0x01-0x7F` XOR that many following bytes;
`0x81-0xFF` skip (byte & 0x7F); `0x80 w16`: 0 ends, bit 15 clear skips w, `10` XORs w & 0x3FFF
following bytes, `11` XORs w & 0x3FFF bytes with the next byte.

## Tiberian Sun / Red Alert 2 (little-endian)

| Offset | Field |
| --- | --- |
| 0 | `u16 0` |
| 2 | `u16 width`, `u16 height` (the canvas) |
| 6 | `u16 frames` |
| 8 | `frames` records of 24 bytes |

A record: `u16 x, y, width, height` (the frame's rectangle on the canvas), `u32 flags`, `u8 r, g, b,
0` (minimap colour), `u32 reserved`, `u32 offset` (0: the frame is empty). Flags: 1 the frame has
transparent pixels, 2 its rows are RLE-zero (only ever together with 1; the samples have 0, 1 and
3). RLE-zero: each row starts with its length in bytes including the length word, then `0 n` is n
transparent pixels and any other byte is a pixel. Otherwise the frame is `width × height` raw bytes.

## Palette

None of the known files carries one; the game supplies it. Reading from a file looks for a `.pal`
of the sprite's own name, then `unittem.pal` and `temperat.pal` in the same folder (768 bytes, six
bits a component, widened by repeating the top bits; a palette with larger values is taken as eight
bits already). Without one, the VGA default palette stands in, so the shapes are visible but the
colours are not the game's. A Tiberian Dawn palette inside the file (flag bit 0) is used when
present.

## Writing

The layout of the file's variant. Tiberian Dawn: every frame LCW on its own, no XOR frames, flags 0,
24-bit offsets (16 MiB at most). Tiberian Sun: each frame raw, or RLE-zero when it has transparent
pixels and that is smaller, data aligned to 8 bytes as in the games' files. From a picture: a
one-frame Tiberian Dawn sprite, quantised to 255 colours with index 0 transparent, and its palette
written beside it as a six-bit `.pal` of the same name.

## Detection

No signature. A file is taken as an SHP when its whole table is consistent: Tiberian Dawn's end
entry equals the file length and every frame offset, format and reference is valid; Tiberian Sun's
records fit the file and the canvas. Other `.shp` files (the Apple II shape tables) fail that test.

## Refused

- A table running past the file, offsets outside the frame data, an unknown frame format, an XOR
  frame whose reference is no LCW frame, an XOR chain on frame 0.
- Frames whose pixel count the remaining data cannot describe (LCW expands at most 16384:1,
  RLE-zero 128:1), more than 2^28 pixels in all, frames outside the canvas; checked before
  allocating.
- LCW or XOR streams that run past their data or write past the frame.

## Unverified

- Loop-frame files (end entry one later) were not among the samples.
- Tiberian Sun flags 2 alone: the wiki calls it impossible, OpenRA reads it as raw rows behind one
  length word. Such frames are refused. Bits above the low byte are ignored, as OpenRA does.
- The in-file palette flag of Tiberian Dawn was not seen in any sample.

# BCLIM — Nintendo 3DS NintendoWare layout image

## Layout

Texel data first, then a 0x28-byte footer that ends the file (little-endian):

| Offset | Size | Field |
|--------|------|-------|
| 0x00 | 4 | `CLIM` |
| 0x04 | 2 | byte-order mark, bytes FF FE |
| 0x06 | 2 | header size, 0x14 |
| 0x08 | 4 | version (bclimtool and the NintendoWare tools: 0x02020000) |
| 0x0C | 4 | file size |
| 0x10 | 2 | section count, 1 |
| 0x12 | 2 | reserved |
| 0x14 | 4 | `imag` |
| 0x18 | 4 | section size, 0x10 |
| 0x1C | 2 | width (visible) |
| 0x1E | 2 | height (visible) |
| 0x20 | 4 | format |
| 0x24 | 4 | image size in bytes |

The texels are PICA200 tiles (see ../PicaTexture/SPEC.md) at the next power of two of each side,
at least 8; the visible picture is the top-left corner.

Format numbers differ from the GPU's: 0 L8, 1 A8, 2 LA4, 3 LA8, 4 HILO8, 5 RGB565, 6 RGB8,
7 RGBA5551, 8 RGBA4, 9 RGBA8, 10 ETC1, 11 ETC1A4, 12 L4, 13 A4. 0x13 is read as ETC1 too
(3DSkit and Every File Explorer name it so) and is kept when written back.

## Detection

No leading magic: the file is recognised by its footer (`CLIM` at end-0x28, `imag` at end-0x14).
Files without the footer are refused, so `.bclim` files are never taken from another reader.

## Writing

Read files are written back byte for byte. Pictures are encoded losslessly as RGBA8 (with alpha)
or RGB8, or in any uncompressed format on request; ETC1/ETC1A4 encoding is refused by name.

## Refused

Format numbers other than the fifteen above; dimensions outside 1..1024; texel data shorter
than the stored size requires. Kuriimu's numbering 18/19 for L4/A4 is not accepted (no other
source agrees).

## Sources

* 3dbrew "BCLIM" (rung 4) and 3DSkit's BFLIM/BCLIM unpacker (GPL-3.0, rung 2: layout and
  numbering only, nothing copied).
* SPICA (public domain, rung 1) through the shared PICA codec.
* Oracle: bclimtool 1.1.1 by dnasdw (no licence, rung 2). It encoded a synthetic 12x10 gradient
  into all 14 formats; the files and SHA-256 hashes of bclimtool's own decodes are the test
  vectors, all 14 match exactly, and our encoder reproduces its texels for the 12 uncompressed
  formats.

## Unverified

No real game files were available. The 0x13 ETC1 alias is accepted from two tools' tables.

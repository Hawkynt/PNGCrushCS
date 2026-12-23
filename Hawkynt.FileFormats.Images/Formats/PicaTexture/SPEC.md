# PICA200 textures (Nintendo 3DS) — shared codec

Used by BCLIM, 3DS BFLIM and CTPK. Not a file format of its own.

## Tiling

Texels are stored in 8x8 tiles; tiles run left to right, then top to bottom, starting with the
top row of the picture. Inside a tile the 64 texels follow a Morton (Z) order, the table being
SPICA's `SwizzleLUT` (0, 1, 8, 9, 2, 3, 10, 11, 16, 17, 24, 25, ...). Tiled dimensions must be
multiples of 8. Some descriptions call the tile order "bottom-up": SPICA's decoder and bclimtool's
output both put the first tile at the top left, and the tests follow them.

## Texel formats (GPU numbering)

| # | Format | Bytes in memory order |
|---|--------|-----------------------|
| 0 | RGBA8 | A, B, G, R |
| 1 | RGB8 | B, G, R |
| 2 | RGBA5551 | u16 LE: R 15-11, G 10-6, B 5-1, A 0 |
| 3 | RGB565 | u16 LE: R 15-11, G 10-5, B 4-0 |
| 4 | RGBA4 | u16 LE: R 15-12, G 11-8, B 7-4, A 3-0 |
| 5 | LA8 | A, L |
| 6 | HILO8 | byte 1 is red, byte 0 green; blue 0 |
| 7 | L8 | L |
| 8 | A8 | A (decoded as black with alpha, as PVRTexTool does) |
| 9 | LA4 | L high nibble, A low nibble |
| 10 | L4 | two texels per byte, low nibble first |
| 11 | A4 | two texels per byte, low nibble first, black |
| 12 | ETC1 | 64-bit little-endian ETC1 blocks, four per tile in Z order |
| 13 | ETC1A4 | each ETC1 block preceded by a 64-bit LE alpha block; texel (x, y) of the block uses nibble x*4+y |

ETC1 blocks are byte-reversed into the usual big-endian order and decoded by the shared ETC1
decoder. 4-bit channels widen by bit replication (v * 17); 5- and 6-bit channels widen by
rounding v * 255 / max, which is what bclimtool (PVRTexTool) produces. SPICA and bit replication
give one more for some values (5-bit 28 is 231 there, 230 here); the oracle decides.

## Encoding

All twelve uncompressed formats are encoded (channels are rounded, luminance is Rec. 601
integer luma). ETC1 and ETC1A4 are refused by name: there is no ETC1 encoder in this
repository yet. Containers pad pictures to their stored size by repeating the last column and row.

## Sources

* SPICA by gdkchan, public domain (rung 1): tile LUT, texel layouts, ETC block order — converted,
  see THIRD-PARTY-NOTICE.PicaTexture.txt.
* 3dbrew "GPU/Texture Format" (rung 4): cross-check of the format list.
* bclimtool 1.1.1 by dnasdw (no licence; rung 2): oracle only, its encodes and
  decodes are the BCLIM test vectors.

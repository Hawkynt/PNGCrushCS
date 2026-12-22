# libgd GD image (`.gd`)

libgd's own uncompressed dump format, written by `gdImageGd` and read by `gdImageCreateFromGd`.
The chunked, zlib-compressed sibling `.gd2` is a different format and lives in `Formats/Gd2`.

## Sources

- **Rung 1**: libgd `src/gd_gd.c` (reader/writer layout, the three header variants, the transparent
  index check) and `src/gd_png.c` (seven-bit alpha to PNG alpha and back), commit
  `3e04b12b67e91bd60528421bbff490eb4b181247`. libgd's licence is permissive; the layout was
  re-expressed, not transliterated. See `THIRD-PARTY-NOTICE.Gd.txt`.
- Oracle: libgd built locally with `-DENABLE_GD_FORMATS=1` (distribution builds disable GD
  support), its `pngtogd` and a 20-line dump harness (`gdImageCreateFromGd`, then per pixel
  `gdTrueColorGetRed/Green/Blue/Alpha` or the palette entry, plus `W H truecolor transparent
  colorsTotal`).

## Layout (all integers big-endian)

| Variant | Header | Palette | Pixels |
| --- | --- | --- | --- |
| GD 1.x palette | `u16 width, u16 height, u8 colorsTotal, u16 transparent` (7 bytes) | 256 × RGB | 1 byte per pixel |
| GD 2.x palette | `u16 FFFF, u16 width, u16 height, u8 truecolor=0, u16 colorsTotal, u32 transparent` (13 bytes) | 256 × RGBA (alpha u8, 0..127) | 1 byte per pixel |
| GD 2.x truecolour | `u16 FFFE, u16 width, u16 height, u8 truecolor=1, u32 transparent` (11 bytes) | — | `u32` ARGB per pixel (alpha 0..127 in the top byte) |

- Alpha is libgd's 7-bit value: 0 opaque, 127 transparent. Read as `255 - ((a << 1) + (a >> 6))`,
  written as `127 - (a >> 1)` (gd_png.c).
- `transparent` is a palette index or an ARGB colour; -1 (all ones) is none. GD 1.x writes 257 for
  none; libgd treats any palette index ≥ `colorsTotal` as none.
- Detection: GD 2.x by the signature word plus a truecolour byte that agrees with it, a non-empty
  size and (palette) `colorsTotal ≤ 256`. GD 1.x has no signature and is found by `.gd` only;
  priority 900 keeps the weak signature behind every stronger one.

## Refusals

- `FF FF` with truecolour byte 1 ("GD 2.0.0–2.0.11 truecolour") is refused, as libgd refuses it.
- `colorsTotal > 256`, zero width or height, pixels or palette running past the end (checked
  before anything is allocated).
- Writer: GD 1.x cannot store a width or height ≥ 65534 (libgd's own limit); the writer only
  produces GD 2.x for new pictures.

## Mapping to `RawImage`

Palette files become `Indexed8` with `max(colorsTotal, highest index + 1)` entries, an alpha table
only when some entry is translucent, and the transparent index forced to alpha 0. Truecolour files
become `Rgba32`; a pixel exactly equal to the transparent ARGB colour gets alpha 0. Writing picks
GD 2.x palette for `Indexed8` with ≤ 256 colours and GD 2.x truecolour otherwise.

## Verified

- Every pixel of the synthetic test files equals libgd's dump; the writer's output equals
  `pngtogd`'s byte for byte; libgd reads back what this writer writes (test with `GD_DUMP`).
- Real files: the 11 dexvert samples (10 GD 1.x 15×20, one 800×600 truecolour) and libgd's own
  `bug00383.gd`/`bug00381_2.gd` read as libgd reads them; `crafted_num_colors.gd` is refused by
  both.

## Not verified

- GD 2.0.0–2.0.11 truecolour files: no sample exists and libgd itself refuses them.

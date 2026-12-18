# Quake / Half-Life miptex lump (.mip)

Issue #773. Read and write.

## Provenance

- Rung 3: `miptex_t` in id Software's Quake `WinQuake/bspfile.h` (name[16], width, height,
  offsets[4]); layout only.
- Rung 4: Valve Developer Wiki "Miptex" and "WAD3 Structure" for the Half-Life palette that
  follows the fourth level (a 16-bit count, then count × RGB) and the warning that editors pad
  the lump, so the count is never inferred from the length. Quake Wiki "Quake palette".
- Rung 2, specification only: Valve's `qlumpy` `quakegrb.c` (writes a count of 256 and 768 bytes
  after mip 3; names beginning with `{` make index 255 transparent).
- Rung 1 vgio `Miptexture` (MIT) was read as a cross-check of the Quake layout; no code from it
  was needed, the layout being four fields.

The lump code is shared: `MipTexLump` reads and writes the lump for this format and for the
existing WAD2 and WAD3 readers and writers, which previously each carried their own unchecked copy.

## Layout

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 16 | name, NUL-terminated |
| 16 | 4 | width |
| 20 | 4 | height |
| 24 | 4 × 4 | offset of each level from the start of the lump |
| 40 | … | four levels, one palette index a pixel, each half the size of the one before |

Half-Life lumps continue after the fourth level with a 16-bit colour count and that many RGB triplets.

## Behaviour

- A lump is read as Half-Life's when a count of 1–256 follows the fourth level and its colours fit
  in the file; otherwise as Quake's, drawn with the canonical Quake palette (`gfx/palette.lmp`,
  the table already in QuakeLmp).
- Half-Life names starting with `{` make index 255 transparent (alpha table).
- A lump whose four offsets are nought (a BSP entry naming a texture kept in a WAD) is refused
  with that reason. Sizes above 16384, offsets inside the header and levels past the end are
  refused before allocating.
- The writer writes Half-Life's layout when the file has a palette and Quake's when it has none.
  `FromRawImage` quantises to 256 colours and writes Half-Life's layout, keeping the colours; the
  smaller levels are point-sampled from the first.
- Detection is by the `.mip` extension; a loose lump has no magic.

## Verified

The 396 miptex lumps of LibreQuake's `lq_dev_legacy.wad` (BSD-3-Clause) were cut out as loose
`.mip` files and read. For every lump the dimensions and the first level's indices matched an
independent extraction made from the `miptex_t` offsets alone, all were read as Quake lumps (no
palette follows), and the renders were inspected by eye. LibreQuake ships its own palette, which
differs from id's in 222 entries, so its colours were not compared.
No Half-Life sample corpus was available; the Half-Life path is checked against hand-built lumps
following `qlumpy`'s layout.

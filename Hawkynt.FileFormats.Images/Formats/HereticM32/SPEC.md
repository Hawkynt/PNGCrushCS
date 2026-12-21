# Heretic II / Soldier of Fortune M32 texture

Issue #759. Read and write.

## Provenance

Rung 3: Raven's `miptex32_t` in the Heretic II qdata `qfiles.h`, shipped in id Software's
GtkRadiant (`tools/quake2/qdata_heretic2/common/qfiles.h`, GPL-2.0-or-later). Only the layout and
its constants were taken; the struct is a list of fields and no code was carried over. No
licence-compatible (rung 1) implementation exists. The Soldier of Fortune variant comes from the
SoF SDK `qfiles.h` (thecybermind/qmm_sdks, no licence, used as a specification only).

Rung 2 material consulted for behaviour only, never copied: Heretic2R `R_LoadM32` (GPL-3.0;
version must be 4, levels are read while `width[i] > 0`) and NetRadiant-custom `LoadM32Buff`.

The issue title names SiN. SiN uses `.swl`, a different format (Valve Developer Wiki, "WAL");
`.m32` belongs to Heretic II and Soldier of Fortune.

## Layout (little-endian, 968-byte header)

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 4 | version, always 4 (`MIP32_VERSION`) |
| 4 | 128 × 4 | name, altname, animname, damagename (NUL-terminated) |
| 516 | 4 × 16 | width per level |
| 580 | 4 × 16 | height per level |
| 644 | 4 × 16 | absolute offset per level |
| 708 | 4 × 3 | flags, contents, value |
| 720 | 4 × 2 | scale_x, scale_y (float) |
| 728 | 4 | mip_scale |
| 732 | 128 | dt_name (detail texture) |
| 860 | 4 × 5 | dt_scale_x, dt_scale_y, dt_u, dt_v, dt_alpha (float) |
| 880 | 4 × 2 | dt_src_blend_mode, dt_dst_blend_mode |
| 888 | 80 | tail: flags2 then 19 words (Heretic II: unused; SoF: `damage_health` float, then 18) |

Each level is RGBA, four bytes a pixel, at its absolute offset. The chain ends at the first level
whose width is nought; at most 16 levels.

## Behaviour

- The reader requires version 4 and at least one level, and checks every level's size and offset
  against the file before allocating anything; a side above 32768 is refused.
- Every header field is exposed; the 80-byte tail is kept verbatim, so both variants round-trip.
- Smaller levels are kept as stored (their sizes are taken from the tables, not assumed to halve).
- `FromRawImage` writes one level and no names; the writer places levels back to back after the header.
- Detection is by the `.m32` extension only: the format has no magic, and version 4 alone would
  claim unrelated files.

## Verified and unverified

79 real `.m32` textures were cut out of the Heretic II demo installer (archive.org `h2_demo_us`,
InstallShield 5 cabinets inflated locally; not redistributable, so none is committed). Every one
was read; the full-size level matched, byte for byte, an independent extraction made from the
struct offsets alone, and the decoded pictures were inspected by eye (skins, foliage, fonts,
sky). All had full mipmap chains starting at offset 968 and empty names.

No Soldier of Fortune file was available: its tail (`damage_health`) is kept but not interpreted.
The GPL dump tool (Heretic2Remastered `DumpTextures.c`) was not built, so no tool comparison ran.

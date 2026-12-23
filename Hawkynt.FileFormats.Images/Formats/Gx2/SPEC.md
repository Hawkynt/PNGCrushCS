# GX2 surfaces (Wii U Latte GPU) — shared tiling and texel decoding

Used by GTX and Wii U BFLIM. Not a file format of its own.

## Tiling

Surface layout follows AMD's addrlib for the R600/R700 family with the Wii U's configuration:
4 banks, 2 pipes, 256-byte pipe interleave, 2048-byte split and row size, 256-byte swap size.
Supported: every tile mode 0..16 (linear general/aligned, 1D thin/thick, 2D/2B/3D/3B thin1/2/4
and thick, linear special) for single-sample colour surfaces, 2D, 3D (volume), cube and arrays,
with the pipe and bank swizzle from bits 8 and 9-10 of the surface's swizzle word. Mip levels
degrade their tile mode as addrlib does (macro to micro tiling for small levels, thick to thin).
Block-compressed formats tile 4x4 blocks as elements.

One deliberate difference from decaf-emu's addrlib and wiiu_swizzle: no dual pitch alignment
(their `isDualPitchAlignNeeded` widens a base-level pitch of an odd number of macro tiles). Cemu's
LatteAddrLib, the Wii U's own variant, does not do it, and the pitch and image size GTX files
store agree with Cemu (a 40x24 RGBA8 2D-tiled surface has pitch 64 and 8192 bytes, not 96 and
12288).

Refused by name: multisampled surfaces and depth surfaces (other address paths in addrlib).

## Texel formats decoded

R8, R4G4, R8G8, R5G6B5, R5G5B5A1, R4G4B4A4, R10G10B10A2, R8G8B8A8 (UNORM and sRGB, sRGB not
linearised), BC1-BC3 (UNORM and sRGB), BC4 and BC5 UNORM. Packed formats name their first
component in the least significant bits and are read little-endian, as Cemu's texture decoders
do. Component selectors (0-3 a channel, 4 zero, 5 one) are applied afterwards. Float, integer,
signed (BC4/BC5 SNORM among them) and depth formats are refused by name.

## Sources

* wiiu_swizzle by ScanMountGoat, MIT (rung 1) — converted, see THIRD-PARTY-NOTICE.Gx2.txt. It
  translates decaf-emu's addrlib (AMD, MIT; rung 1) and takes the six constants above from Cemu
  (MPL-2.0; rung 1 since #1891).
* Cemu's Latte texture decoders (MPL-2.0, rung 1): component order of the packed formats.
* Oracles: wiiu_swizzle's test surfaces, captured from Cemu with index-pattern textures (only
  their SHA-256 values are committed; BC1 1024x1024, BC1 256x256 with 8 mips, the base level of
  BC3 1024x256 with 11 mips (the capture holds only that level) and a 64x64 BC1 cube with 2 mips
  all match), and files written by GTX-Extractor 5.4 and
  BFLIM Extractor 2.3 (AboodXD, GPL-3.0, rung 2: run as oracles only).

## Unverified

Tile modes 3 (1D thick), 5/6/9/10 (thin2/thin4), 12-15 (3D/3B) and the 16x16x16 thick volume
have no committed vector.

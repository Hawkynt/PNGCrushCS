# Nintendo Switch BNTX texture container

Issue #766. Read and write; every texture and array layer is one picture.

## Provenance

- Rung 1, converted: BntxLibrary (C#, MIT) for the container layout, the relocation table and the
  resource-dictionary builder; tegra_swizzle (Rust, MIT, with GOB functions from Ryujinx, MIT) for
  the Tegra X1 block-linear layout, which lives in the shared
  `Codecs/ConsoleTextures/TextureSwizzle.cs`. See `THIRD-PARTY-NOTICE.Bntx.txt` and
  `THIRD-PARTY-NOTICE.ConsoleTextures.txt`.
- Rung 4: kinnay's Nintendo-File-Formats wiki (`bntx.md`, `switch/binary.md`, `nvn.md`) for field
  names, the format codes and the Switch 2 platform tag.
- Oracles, run locally: BNTX-Editor (Python, GPL-3.0) and jam1garner's bntx (Rust, no licence, so
  run only and never read for code).

## Layout (little-endian)

| Offset | Size | Field |
| ---: | ---: | --- |
| 0x00 | 8 | `BNTX\0\0\0\0` |
| 0x08 | 4 | version (micro, minor, major u16; 4.0) |
| 0x0C | 2 | byte-order mark `FF FE` |
| 0x0E | 1 | alignment, log2 |
| 0x0F | 1 | target address size (0x40) |
| 0x10 | 4 | file name offset (the string's characters) |
| 0x16 | 2 | first block offset (the string pool) |
| 0x18 | 4 | relocation table offset |
| 0x1C | 4 | file size |
| 0x20 | 4 | platform: `NX  `, or `Ounc` for the Switch 2 |
| 0x24 | 4 | texture count |
| 0x28 | 8 | texture pointer table |
| 0x30 | 8 | `BRTD` data block |
| 0x38 | 8 | `_DIC` name dictionary |
| 0x40 | 8 | memory pool (0x140 bytes) |

A `BRTI` block per texture: flags (0x10, bit 0 the stored layout is used), storage dimension,
tile mode (0x12: 0 block linear, 1 pitch linear), swizzle, mip count (0x16), sample count, format
(0x1C: type << 8 | channel type), usage, width, height, depth, array length (0x24–0x30), packaged
layout (0x34, low 3 bits the block height log2), image size (0x50), alignment, channel mapping
(0x58, four bytes: 0 zero, 1 one, 2–5 R, G, B, A), image dimension, then pointers to the name, the
container, the mip offset table (one u64 per level, at 0x2A0), user data and the GPU-side texture
and view memory. Strings are a u16 length and the UTF-8 characters with a NUL.

## Behaviour

- Detected by the eight-byte magic. Big-endian files and unknown platforms are refused.
- Decoded: R4G4, R8, R4G4B4A4, R5G5B5A1, B5G5R5A1, R5G6B5, B5G6R5, R8G8, R16, R8G8B8A8, B8G8R8A8,
  R9G9B9E5, R10G10B10A2, R11G11B10, R16G16, R32, R16G16B16A16, R32G32, R32G32B32A32, BC1–BC7 (BC6H signed and unsigned) and all
  ASTC LDR footprints 4×4–12×12, with the channel mapping applied. Floats are clamped to 0–1.
- Refused by name: A4B4G4R4 and A1B5G5R5 (sources disagree on bit order), depth-stencil formats,
  R32G32B32, signed BC4/BC5, 3D textures, anything unknown.
- Block linear uses the stored block height when flag bit 0 is set, else the hardware rule. Smaller
  levels follow the hardware rule; the full-size level is halved once when the texture is shorter
  than half a block, as BNTX-Editor does — files written by Nintendo's tools are unaffected, files
  from jam-bntx (which stores 16 GOBs for every texture) only draw correctly this way. Layers are
  separated by the aligned size of a whole mip chain.
- Refused before allocating: sides above 16384, more levels than the chain or 15, arrays above 2048,
  pointers or levels outside the file.
- Writing follows BntxLibrary: header, memory pool, pointer table, string pool, dictionary, BRTI
  blocks, BRTD aligned to the file alignment, relocation table with two sections. User data and the
  GPU memory blocks are not kept. `FromRawImage` writes one R8G8B8A8 UNORM block-linear texture.

## Verification

- jam-bntx wrote R8G8B8A8 SRGB textures from synthetic PNGs of 32×16, 37×21, 48×40, 64×64, 100×60,
  128×128, 256×128 and 300×130: all decode to their source PNG except 100×60, which BNTX-Editor
  decodes identically to this package and which jam's own decoder does not read either.
- BNTX-Editor reads every file this package writes back from those and deswizzles the same bytes.
- The tests check the block-linear layout against BNTX-Editor's swizzler for five shapes (4, 8 and
  16 bytes per element, block heights 2–16) and the dictionary against BntxLibrary.

## Unverified

- No game file was used. Mipmaps, array layers, BC and ASTC textures, pitch-linear textures, the
  Switch 2 GOB order and the packed 16-bit formats are checked against hand-built data only.

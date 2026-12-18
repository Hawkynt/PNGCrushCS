# CTPK — Nintendo 3DS texture package

## Layout (little-endian)

Header, 0x20 bytes: `CTPK`, version u16 (1), texture count u16, texture data offset, texture
data size, hash table offset, conversion info offset, 8 reserved bytes.

Texture entries, 0x20 bytes each, right after the header: name offset (absolute), data size,
data offset (relative to the texture data section), PICA format u32 (GPU numbering, see
../PicaTexture/SPEC.md), width u16, height u16, mip level count u8, type u8 (0 cube, 1 1D,
2 2D), cube direction u16, offset of the entry's mip size list divided by 4 (absolute), timestamp.

Then for each entry a list of u32 mip level sizes, the names (Shift-JIS, NUL-terminated), the
hash table (entries of CRC-32 of the name and texture index, sorted by hash, aligned to 8) and
one 4-byte conversion info per texture (format, unknown, compressed flag, ETC1 quality). Each
texture's data starts 0x80-aligned in the data section; level 0 comes first.

## Mapping

Each texture's level 0 is one image (multi-image). Read files are written back byte for byte;
the writer otherwise lays the sections out in the order above.

## Writing

Pictures become one texture named "texture" in RGBA8 (with alpha) or RGB8; several pictures and
any uncompressed format via `FromRawImages`. Sides must be multiples of 8 up to 1024. ETC1
encoding is refused by name.

## Refused

Zero textures, entries or sections outside the file, unknown formats, sides that are not
multiples of 8 or exceed 1024, no mip level, level 0 larger than the entry's data.

## Sources

* 3dbrew "CTPK" (rung 4): header and entry layout.
* Kuriimu, FE3D and FEAT CTPK code (GPL, rung 2): facts only — the mip-size offset is the absolute
  offset divided by 4 (FE3D and FEAT agree), the hash is CRC-32 of the Shift-JIS name, and the
  conversion info layout. Nothing copied.
* Oracle: ctpktool 1.1.2 by dnasdw (no licence, rung 2). It opened a package this writer made
  with one 16x16 texture per PICA format and exported all 14; our decode equals every export
  (the random ETC1 blocks are kept in individual mode, differential overflow being undefined).
  ctpktool then re-encoded all 14 textures into that package through PVRTexTool; the result
  (committed, gzipped) reads and writes back byte for byte and decodes exactly as ctpktool
  exports it.

## Unverified

No real game files were available. Cube maps and mip chains are kept as stored but only level 0
of the first face is decoded.

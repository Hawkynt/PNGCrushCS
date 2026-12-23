# Unreal Engine 1/2 texture package (UTX)

Issue #779. Read and write.

## Sources

- **Rung 1:** UE Viewer (MIT, Konstantin Nosov) — `Unreal/UnrealPackage/UnPackage2.cpp` (summary,
  name, import and export tables), `Unreal/UnObject.cpp` (UE1/UE2 `FPropertyTag`),
  `Unreal/UnCoreSerialize.cpp` (`SerializeLazyArray`), `Unreal/UnCore.h` (`FColor`),
  `Unreal/UnrealMaterial/UnMaterial2.h` (`ETextureFormat`, `FMipmap`, `UPalette`),
  `Unreal/UnrealMaterial/UnTexture2.cpp` (`UTexture::Serialize`, `GetTexturePixelFormat`),
  `Unreal/UnrealMaterial/UnTexture.cpp` (texel decoding). Converted; see
  THIRD-PARTY-NOTICE.Utx.txt.

## Layout (little-endian)

```
0x00 u32 tag 0x9E2A83C1   u16 file version   u16 licensee version   u32 package flags
0x0C i32 name count, name offset, export count, export offset, import count, import offset
0x24 version < 68: i32 heritage count, heritage offset
     version >= 68: 16-byte GUID, i32 generation count, (i32 export count, i32 name count) × count
```

A *compact index* is one to five bytes: the first holds the sign (bit 7), a continuation flag
(bit 6) and six value bits; each following byte seven value bits and a continuation flag (bit 7).

- Name: version < 64 a NUL-terminated string, else a compact-index length (negative: UTF-16
  characters) and the characters with their NUL; then `u32` flags.
- Import: class package (name index), class name (name index), `i32` package, object name.
- Export: class (object reference), super (object reference), `i32` package, object name,
  `u32` object flags, serial size (compact index) and, when non-zero, serial offset.

Object references: 0 none, *n* > 0 export *n*−1, *n* < 0 import −*n*−1.

Every export whose class is the import named `Texture` is a texture. Its serial data is the tagged
property list, then the mips:

- Property tag: name index (`None` ends the list), info byte (type in bits 0–3, size code in
  bits 4–6 — 1, 2, 4, 12, 16 bytes, or a following u8/u16/i32 size —, array flag in bit 7; a struct
  adds its struct name), an array index when the flag is set (not for bools, whose value is the
  flag), then the data. Bools carry no data. Read: `Format` (byte), `Palette` (object), `bMasked`.
- Mips: compact-index count, each `[i32 skip offset when version > 61]`, compact-index byte count,
  the bytes, `i32 USize, i32 VSize, u8 UBits, u8 VBits`.

A `Palette` export holds an empty property list and a compact-index count of R, G, B, A colours.

Formats (UE1 = file version < 100, the generations differ from code 6 on):

| Code | UE1 | UE2 | Decoded as |
| --- | --- | --- | --- |
| 0 | P8 | P8 | palette lookup |
| 3 | DXT1 | DXT1 | BC1 with its one-bit alpha |
| 4 | RGB8 | RGB8 | bytes B, G, R |
| 5 | RGBA8 | RGBA8 | bytes B, G, R, A |
| 6 | DXT3 | NODATA (refused) | BC2 |
| 7 | DXT5 | DXT3 | BC3 / BC2 |
| 8 | — | DXT5 | BC3 |
| 9 | — | L8 | grey |
| 13 | — | DXT5N | BC3, channels as stored |
| 14 | — | 3DC | BC5 (red, green) |

Palette alpha: UE2 keeps the stored alpha and clears entry 0's (UE Viewer). UE1 renderers ignore
palette alpha; the reader makes every entry opaque and entry 0 transparent when `bMasked` is set.

Each `Texture` export is one image, in export order; `ToRawImage(file, i)` decodes the first mip of
texture *i* that holds data (some packages leave the largest levels empty).

## Writer

Summary, object data, name table, import table (`Core.Package Engine`, `Core.Class Texture`,
`Core.Class Palette`), export table (palettes, then textures). Each texture writes `Format`,
`Palette` (when it has one), `USize`, `VSize`, `UBits`, `VBits`, `bMasked` (when set), `None`, and
its mips with correct lazy-array skip offsets for its file version. Textures naming the same
palette share one palette export. `FromRawImage` writes a UT2004 package (version 128, licensee 29)
with one RGBA8 texture of one level (lossless).

## Detection

The tag 0x9E2A83C1 is shared by every Unreal package (maps, sounds, scripts, UE3 `.upk`);
`MatchesSignature` also requires a file version of 60–170 (UE1/UE2), and reading refuses a package
without a `Texture` export. No other image format in this repository uses the tag.

## Refused

- `NotSupportedException`: file versions above 170 (Unreal Engine 3 and later); UE1 formats 1 and 2
  (RGBA7/RGB16), UE2 TEXF_RGBA7, TEXF_RGB16, TEXF_NODATA, TEXF_G16, TEXF_RRRGGGBBB, TEXF_CxV8U8, and
  unknown codes.
- `InvalidDataException`: truncated tables or objects, tables larger than the file, compact indices
  over five bytes, more than 4096 properties or 32 mips, levels shorter than their size, textures
  with a script stack frame.
- Not read: licensee layouts that change the tables or the texture record (Splinter Cell,
  Bioshock, Unreal Championship 2, Lineage 2's encrypted packages …), UE1 compressed mips
  (`bHasComp` — the ordinary mips are read), procedural texture classes (`FireTexture`,
  `WetTexture` …), `Cubemap` (faces are separate textures and are read as such).

## Verification

`TeamSymbols_UT2003.utx` (Unreal Tournament 2004, package version 126, licensee 29; 58 textures,
55 DXT5 and 3 RGBA8) reads completely; all textures decode and the first one shows the expected white
team symbol on transparent ground. No pixel oracle was run (UE Viewer needs the game to export).
The file is commercial game data and is not committed; the tests use synthetic packages written by
the writer and hand-assembled UE1 tables.

## Unverified

- UE1 packages (Unreal, Unreal Tournament 1999): only synthetic tests; the UE1 property and P8 paths
  follow UE Viewer but have not met a real file.
- Licensee variants with their own package tags or serialisation (a file tagged `C2 83 2A 9E` was
  seen and is refused as foreign) are not handled.
- Only P8, DXT5 and RGBA8 texels came from a real file; the other decoded formats (DXT1/3, RGB8,
  L8, UE1 formats) are covered by synthetic tests.

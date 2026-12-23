# EA SSH shape archive ('SHPS')

Issue #755. PlayStation 2 texture archives of EA games (`.ssh`, signature `SHPS`). Read and write.
Each image entry is exposed as an image.

## Provenance

- Rung 1: [Gibbed.RefPack](https://github.com/gibbed/Gibbed.RefPack) (zlib), converted for RefPack
  decompression.
- Rung 1: [PuyoTools](https://github.com/nickworonekin/puyotools) `DataSwizzler.cs` (MIT), converted
  for PS2 PSMT8/PSMT4 texel addressing.
- Rung 1: [Scarlet](https://github.com/xdanieldzd/Scarlet) `PS2.cs` (MIT) for the CSM1 palette
  reorder and GS alpha scaling.
- Rung 2: EA-Graphics-Manager and ReverseBox (GPL) were read for the layout and used only as
  oracles. No code was copied.

See THIRD-PARTY-NOTICE.EaSsh.txt.

## Layout (little-endian)

The archive starts with `SHPS`, a u32 total size, a u32 entry count, and a 4-byte version
(for example `G357`). Then comes a directory of (4-character tag, u32 offset) pairs. A whole file
may be RefPack-compressed (`0x10FB` header). It is decompressed first.

Each entry starts with a 16-byte header:

- u8 type (bit 7 = the entry is RefPack-compressed);
- u24 offset to the next attachment (0 = none);
- u16 width, u16 height;
- u16 centre x, u16 centre y;
- u16 shape x (0x2000 = swizzled), u16 shape y (mip-map count in the top 4 bits).

The pixel data follows. Attachments (palettes, names, metadata) are chained by the 24-bit offset.
An entry ends at the next entry's offset, or at the end of the file less a `CRCF` trailer.

| Type | Pixels |
| --- | --- |
| 0x01 | 4-bit palettized, low nibble first |
| 0x02 | 8-bit palettized |
| 0x03 | RGBA 5551 |
| 0x04 | RGB 888 |
| 0x05 | RGBA 8888, GS alpha (0x80 = opaque) |
| 0x21 | palette, RGBA 8888 with GS alpha; CSM1-ordered if shape x has 0x2000 |
| 0x23 | palette, RGBX 5551 |
| 0x24 | palette, RGB 888 |
| 0x2A | palette, BGRA 8888 / BGR 888 |

A palettized image takes the palette from its own attachment, or else from the first palette entry
in the archive. A palette entry on its own is shown as a strip of its colours. GS alpha is scaled
as `min(255, a × 255 / 128)`.

The writer stores one RGBA 8888 entry (type 5) with GS alpha, uncompressed, with 16-byte aligned
records.

## Refused

- `ShpS` (Xbox / GameCube variants), by name.
- GST types 0x08–0x0F (no source describes them).
- Swizzled RGBA 5551.
- Compressed entries that are not RefPack, and RefPack streams that read or copy out of bounds or
  declare more than 257 × the input length.
- Directory entries outside the file, and pixel data shorter than width × height requires. This is
  checked before allocating.
- Palettized images with no palette anywhere in the archive.

## Verification

- PSMT8 and PSMT4 unswizzling and the palette reorder match ReverseBox on generated data at several
  sizes (SHA-256 values in the tests). PuyoTools' 4-bit addressing agreed exactly with ReverseBox at
  32² to 512².
- RefPack decoding was tested with hand-built streams for every command form.

## Unverified

- No real `.ssh` files were available.
- Whether GS alpha scaling is right for every EA title.
- The pixel order of swizzled RGBA 5551 (refused).

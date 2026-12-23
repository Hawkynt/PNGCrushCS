# BRender pixelmap (`.pix`)

Issue #751. Argonaut's BRender engine stores textures, palettes and shade tables as binary
"datafiles" of pixelmap chunks (Carmageddon, I-War, Defiance and BRender's own demos). Read and
write. Every pixelmap in a file is one image. Only `.pix` is registered: palettes (`.pal`) and shade
tables (`.tab`) are the same layout and are recognised by their signature under any name, but
claiming `.pal` would hand every palette file of other programs to this reader.

## Provenance

Rung 1 (as reference): the original BRender 1.3.2 source, released by Argonaut under MIT
([foone/BRender-v1.3.2](https://github.com/foone/BRender-v1.3.2)): `core/fw/datafile.c` and
`datafile.h` (chunk and block encoding, chunk ids), `core/pixelmap/pmfile.c` (pixelmap load/save),
`core/inc/pixelmap.h` and `core/pixelmap/pmmem.c` (pixel types and their file element sizes). The
older [BRender-1997](https://github.com/foone/BRender-1997) tree has the same enumeration and table.
The C# was written from this layout rather than converted: the C is an engine that loads
files into its own memory structures, so only the layout and the tables carry over.

Rung 1: the default palette is FFmpeg's `std_pal_table` (`libavcodec/brenderpix.c`,
LGPL-2.1-or-later), copied exactly; see `THIRD-PARTY-NOTICE.BRenderPix.txt`. It is identical to
`STD.PAL` from Argonaut's robot demo.

## Layout (big-endian throughout)

A chunk is `u32 id`, `u32 length`, `length` bytes.

| Id | Name | Body |
| --- | --- | --- |
| 0x12 | FILE_INFO | `u32 type` (2 = pixelmap), `u32 version` (2). Always first; the 16 bytes `00000012 00000008 00000002 00000002` are the signature. |
| 0x03 | OLD_PIXELMAP | `u8 type`, `u16 row_bytes`, `u16 width`, `u16 height`, `u16 origin_x`, `u16 origin_y`, NUL-terminated identifier |
| 0x3D | PIXELMAP | as OLD_PIXELMAP with `u16 mip_offset` before the identifier |
| 0x21 | PIXELS | `u32 count`, `u32 element_size`, `count × element_size` bytes |
| 0x22 | ADD_MAP | empty: pops the pixelmap on top of the stack and attaches it as the colour map of the one below |
| 0x00 | END | empty: the pixelmap on top of the stack is complete |

Chunks are interpreted as a stack, as `DfChunksInterpret` does: a header pushes a pixelmap, PIXELS
fills the top one, ADD_MAP attaches, END pops a finished pixelmap. Unknown chunks are skipped.
`row_bytes` is ignored on reading (BRender recomputes it as width × bytes per pixel); pixels are
packed rows from the top. On a little-endian machine BRender swaps every element of
`element_size` bytes, so multi-byte pixels are stored most significant byte first.

| Type | Name | Element size | Decoded as |
| --- | --- | --- | --- |
| 3 | INDEX_8 | 1 | Indexed8 |
| 4 | RGB_555 | 2 | `0RRRRRGG GGGBBBBB` → RGB24 |
| 5 | RGB_565 | 2 | `RRRRRGGG GGGBBBBB` → RGB24 |
| 6 | RGB_888 | 3 | R, G, B → RGB24 |
| 7 | RGBX_888 | 4 | pad, R, G, B → RGB24 |
| 8 | RGBA_8888 | 4 | A, R, G, B → RGBA32 |
| 13 | ALPHA_8 | 1 | Gray8 (the opacity) |
| 17 | BGR_555 | 2 | `0BBBBBGG GGGRRRRR` → RGB24 |
| 18 | RGBA_4444 | 2 | `AAAARRRR GGGGBBBB` → RGBA32 |

Five- and six-bit fields expand by bit replication, four-bit fields by × 17.

A mipmapped pixelmap (`mip_offset` ≠ 0) carries its smaller levels after the first in the same
PIXELS block; only the first level is kept.

## Palette

A colour map is a nested pixelmap of type RGBX_888 (also accepted: RGB_888, RGBA_8888) with at most
256 entries, usually 1 × 256 named `palette`. An indexed pixelmap without one is drawn through a
companion: reading from a file looks for a `.pal` of the same name, then `std.pal` in the same
folder (both must be BRender pixelmap files). Without either, BRender's `std.pal` built in here is
used: 64 greys, then 32-entry ramps of blue, green, cyan, red, magenta and yellow.

## Writing

BRender 1.3's `BrPixelmapSaveMany` layout: FILE_INFO, then per pixelmap a PIXELMAP (0x3D) header with
mip offset 0, its colour map (RGBX_888, 1 × entries, `palette`) and ADD_MAP when it has one, PIXELS,
END. From a picture: Indexed8 is kept with its palette; anything with transparency becomes
RGBA_8888; everything else RGB_888.

## Refused

- Anything but a binary pixelmap datafile version 2: text datafiles (`*FILE_INFO`), model, actor
  and material files.
- Pixel types this reader does not decode, by name: INDEX_1/2/4, YUYV_8888, YUV_888, DEPTH_16/32,
  INDEXA_88, NORMAL_INDEX_8, NORMAL_XYZ, the 3D-accelerator extension types (RGB_332, DEPTH_8,
  ARGB_8888 and later).
- A PIXELS block whose element size does not match the pixel type, or which is shorter than
  width × height, or a chunk running past the end of the file. These are checked before any pixel
  buffer is allocated.
- Colour maps of more than 256 entries.

## Verification

- FFmpeg 7's `brender_pix` decoder (the issue's oracle) on hand-built files of types 3 (with and
  without a colour map), 4, 5, 6, 7 and 8: identical RGB/RGBA output, committed as expected values in
  the tests.
- Local only (not committed): the eight sample sets at samples.ffmpeg.org/game-formats/brender/
  (`brender_pix.tar.gz`, robot.zip, mfcrobot.zip): of their 19 `.PIX`, `.PAL` and `.TAB` files, 18
  decode to the same first pixelmap as FFmpeg; the 19th is the type-18 file below.

## Unverified

- Type 18. BRender 1.3.2 and the 1997 tree both name it RGBA_4444, and the 3dfx driver hands it to
  Glide as ARGB_4444, which is what is read here. FFmpeg decodes 18 as grey + alpha (YA8). Its only
  sample (`18-0-EXPPRIM.PIX`, 64 × 64) renders implausibly either way, so the type is decoded per the
  normative source and the disagreement stands.
- Types 13 and 17 and mipmapped pixelmaps: no sample.

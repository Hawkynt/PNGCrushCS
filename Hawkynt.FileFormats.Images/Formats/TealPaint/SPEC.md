# TealPaint Palm database (Data/TlPt)

Issue [#871](https://github.com/Hawkynt/PNGCrushCS/issues/871).

## Evidence and scope

The [vendor utility archive](http://www.tealpoint.com/download/dev/paintdev.zip) (paintlib, rlecode, colorlib and PicUtil) is described in the [issue's sourcing notes](https://github.com/Hawkynt/PNGCrushCS/issues/871#issuecomment-7786483845). Its code is all-rights-reserved: sourcing rung 2, wire-format facts only, no code copied. The archive and the vendor clip-art/background databases could not be retrieved for this change. The [TealPaint 4.44 manual](https://manualzz.com/doc/7276272/tealpoint-software-tealpaint-4.44-paint-and-animation-sof...) independently describes 1-, 2-, 4- and 8-bit pictures and PicUtil's image list/import/export. [Palm OS bitmap documentation](https://palm.wiki/development/docs/601/PalmOSReference/Bitmap.html) and the [Palm system palette](https://android.googlesource.com/platform/external/ImageMagick/+/2b5c0a93a867c6f46ba32ea89c1f7aef8ed44d38/coders/palm.c) describe the indexed colours.

This is the supported **single-tile, uncompressed** subset. Multi-record databases of independent single-tile images expose all records as pages, in directory order. The format also has tiled/layered and RLE variants. The available notes do not establish tile grouping or which low control bit means literal/run, so those variants must not be silently decoded as a different image. Depths above eight, unknown flags/compression, resource databases and chained directories are not supported. No external oracle claim is made.

## Wire layout

All integers are big-endian. The Palm record database header is 78 bytes; bytes 60–67 are exactly ASCII DataTlPt. The 16-bit record count at 76 is followed by count eight-byte entries (32-bit absolute record offset, one attribute byte, three ID bytes). Record offsets must be strictly increasing and outside the table; their ends are the next offset or end of file.

Each record begins with:

| Offset | Type | Meaning |
| ---: | --- | --- |
| 0 | u32 | Thumbnail offset |
| 4 | u32 | Thumbnail size |
| 8 | u32 | Raster offset |
| 12 | u32 | Raster size |
| 16 | u32 | Name offset |
| 20 | u8 | Flags: 1 template, 2 memo, 4 colour thumbnail |
| 21 | u8 | Compression: 0 raw, 1 RLE |
| 22 | u16 | Width |
| 24 | u16 | Height |
| 26 | u16 | Depth |

Offsets in this header are relative to the record. The monochrome thumbnail occupies 88 bytes (16-byte bitmap header plus 18 rows of four bytes); with the colour thumbnail flag the additional area is 360 bytes. The memo precedes the name when present. Names are NUL-terminated. Existing thumbnail, name, memo, flags, record IDs, database name and other header fields are preserved byte-for-byte when a parsed database is written back.

Raw raster pixels are MSB-first at 1/2/4 bits, one index per byte at 8 bits. Each single-tile row is padded to the Palm stride for **160** pixels, irrespective of visible width. Indices at 1/2/4 bits use the descending Palm grey ramp (zero white); 8-bit uses the standard Palm 256-colour system palette. No transparency is implied. Read only dimensions 1–160 in each direction in this subset; validate the full raw body length before allocating pixels.

New images use compression zero, one record, conventional Palm directory with two padding bytes, a monochrome Palm bitmap thumbnail sampled to 20 by 18, no memo or template flag and a NUL-terminated name. The writer preserves input geometry within the single-tile bounds and chooses the smallest grey depth for exactly representable grey colours, otherwise maps to the fixed Palm 8-bit palette. Arbitrary RGB is therefore quantized; no loss is expected for representable colours. The writer's thumbnail/header choices still need PicUtil confirmation.

## Observable behaviour

- Given a database with two independently authored raw records, when decoded, then the frame count and order follow the record list, pixels use the visible width rather than padding, and header info agrees with the first frame.
- Given a database with the wrong type or creator, malformed offsets, a truncated body, unsupported depth or compression, when decoded, then a descriptive InvalidDataException is raised.
- Given an image with representable colours and odd geometry, when encoded and decoded, then visible pixels and dimensions match; writing an unchanged decoded database preserves the bytes.
- Given PNG, BMP or JPEG bytes renamed to .pdb, when detected, then the TealPaint signature does not match.
- Given a PNG of representable colours, when converted through the viewer to TealPaint and back, then the visible pixels match.

## Remaining conformance work

Obtain the vendor archive to resolve RLE packet polarity/framing, tile grouping/layer placement, record size limits, metadata semantics and >8-bit encoding. Run PicUtil/NConvert against vendor databases and against newly written databases (including thumbnail and edge geometry); compare pixels and metadata. No fixtures from those sources have been redistributed.

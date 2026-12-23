# TealPaint Palm database (Data/TlPt)

Issue [#871](https://github.com/Hawkynt/PNGCrushCS/issues/871).

## Evidence

Sourcing rung 2. TealPoint's [developer archive](http://www.tealpoint.com/download/dev/paintdev.zip) (paintlib, rlecode,
colorlib and PicUtil 6.00.01, © 1997–2004 TealPoint Software, all rights reserved) was read to derive this
specification and built, unmodified, into a local oracle; none of its code is in this repository. Constants (the
palette, the index remap tables, the new-database header) are the vendor's values. The
[TealPaint 4.44 manual](https://manualzz.com/doc/7276272/tealpoint-software-tealpaint-4.44-paint-and-animation-sof...)
and the [Palm OS bitmap documentation](https://palm.wiki/development/docs/601/PalmOSReference/Bitmap.html) agree on
1-, 2-, 4-, 8- and 16-bit pictures.

## Database

All integers are big-endian. The Palm record database header is 78 bytes; bytes 60–67 are ASCII `DataTlPt`. The 16-bit
record count at 76 is followed by count eight-byte entries: a 32-bit absolute record offset, an attribute byte and a
three-byte unique ID. Offsets are strictly increasing and lie after the table; a record ends at the next offset or at
the end of the file. The bytes between the table and the first record (two zero bytes in a new database) are kept.

## Record

| Offset | Type | Meaning |
| ---: | --- | --- |
| 0 | u32 | Thumbnail offset; also the header size. Below 28 the record predates the depth field and is 1-bit. |
| 4 | u32 | Thumbnail size |
| 8 | u32 | Body offset |
| 12 | u32 | Body size |
| 16 | u32 | Name offset |
| 20 | u8 | Flags: 1 template (name continues `:<database>:<number>`), 2 memo before the name, 4 colour thumbnail |
| 21 | u8 | Compression: 0 none, 1 RLE |
| 22 | u16 | Record width |
| 24 | u16 | Record height |
| 26 | u16 | Depth: 1, 2, 4, 8 or 16 |

Offsets are relative to the record. The monochrome thumbnail is a 16-byte Palm bitmap header (20, 18, row bytes 4, then
zeros) and 18 rows of four bytes; with flag 4 a 20 × 18 eight-bit thumbnail of 360 bytes follows. Names are
NUL-terminated.

## Body

Rows run top to bottom with no row padding beyond the pixel counts below; each row starts on the next byte.

| Depth | Pixels per row stored | Sample | Colour |
| ---: | --- | --- | --- |
| 1 | width rounded up to 16 | MSB first | set is black, clear is white |
| 2 | width rounded up to 4 | MSB first | palette[remap2[v]], remap2 = 0, 221, 218, 255 |
| 4 | width rounded up to 2 | high nibble first | palette[remap4[v]], remap4 = 0, 224, 223, 25, 222, 221, 50, 220, 219, 165, 218, 217, 190, 216, 215, 255 |
| 8 | width rounded up to 2 | one byte | palette[v] |
| 16 | width rounded up to 2 | big-endian RGB565 | r = bits 15–11 << 3, g = bits 10–5 << 2, b = bits 4–0 << 3 |

The palette is the Palm 256-colour system palette: index r6·18 + g6 + b6·6 for r6, g6 < 6 and b6 ≤ 2, b6·6 + 90 for
b6 ≥ 3 (TealPoint's table), level 255, 204, 153, 102, 51, 17 for step 0–5; then eight greys 34, 68, 85, 119, 136, 170,
187, 221, then 238 and 204 grey, 136/0/0, 136/0/136, 0/136/0, 0/136/136, and black for the rest. The exact 256 entries
are in `TealPaintPalette.cs`, taken from the vendor's builder.

RLE (compression 1) runs over the whole body as one byte stream: a control byte c gives a count of 1 + (c >> 1); an
odd c repeats the next byte count times, an even c copies the next count bytes. The stream ends when the rows are
complete; running out of body bytes first is an error. Any other compression value is refused.

## Images, tiles and layers

A picture is one or more records named `#(column,row) - WIDTHxHEIGHT title`, optionally `#(c,r) - WxH {layer/layers} title`.
A record starts a new picture when its column and row are 0 and its layer is at most 1. The picture is WIDTH × HEIGHT,
cut into 160 × 160 tiles, rows of tiles top to bottom and tiles left to right; with layers, all tiles of layer 1 come
first, then layer 2 and so on. Layer 1 is copied; every later layer is drawn over it except where its pixel is white
within 7 (every channel ≥ 0xF8), which is transparent. A record whose name does not follow the pattern is a picture of
its own, at the record's width and height.

paintlib's own export returns a picture of exactly one tile at the record's 160 × 160, padding included; this reader
uses the size the name gives for every picture, so a 75 × 41 picture reads as 75 × 41. Padding is white at every depth.

## Writing

A written database matches what PicUtil writes: the vendor's new-database header (database name from the title, 31
bytes at most), two zero bytes after the table, record attributes and IDs zero. Every picture is cut into 160 × 160
tile records named `#(c,r) - WxH title`, each with the record size 160 × 160, padding white, the monochrome thumbnail and,
at depth 8 and 16, the colour thumbnail. A body is RLE-compressed when that is smaller. The depth is the smallest that
holds every colour exactly: 1 (black and white only), 2, 4, 8 (the palette colours of each depth), otherwise 16-bit
RGB565, which keeps the top 5, 6 and 5 bits. Alpha is composited onto white, since the format has none. Thumbnails are
nearest-neighbour samples of the picture: dark below grey 127 in the monochrome one, the nearest palette colour in the
colour one.

A database read and written unchanged keeps every byte: the header, the bytes after the table, record attributes and
IDs, thumbnails, names, memos, flags and any bytes a record holds after its name.

## Observable behaviour

- Given databases PicUtil's library wrote at depths 1, 2, 4, 8 and 16, with RLE and uncompressed bodies, several
  tiles and two pictures, when decoded, then every pixel is what paintlib's own export gives.
- Given a database this writer made, when paintlib exports it, then it gives back the written pixels; layered and
  single-record pictures written by hand decode as paintlib composes them.
- Given the wrong type or creator, offsets out of order or past the end, a truncated record, body or RLE stream, an
  unsupported depth or compression, or a picture missing tiles, when decoded, then an InvalidDataException says which.
- Given a picture of palette colours at odd sizes, when written and read, then size and every pixel are kept; an
  unchanged decoded database writes back byte for byte.
- Given PNG, BMP or JPEG bytes renamed to .pdb, when detected, then the TealPaint signature does not match.
- Given a PNG of representable colours, when converted through the viewer to TealPaint and back, then the pixels match.

## Oracle

`Tools/parity/tealpaint/` holds the driver (`tealpaint_oracle.c`) that links the unmodified vendor sources, and how to
build it. `TealPaintOracleTests` runs it when `TEALPAINT_ORACLE` names the binary; the fixtures under
`Tests/.../TealPaint/Fixtures` were written by it, and their expected pixels are what its export printed. Three vendor
defects are worked around in the driver, not reproduced: PicUtil's import refuses an empty database, the 8-bit reducer
expects blue, green, red, and adding a picture below depth 8 frees a colour thumbnail it never allocated (after the
file is complete).

# Gatan DigitalMicrograph DM3 / DM4 (`.dm3`, `.dm4`)

Issue #706. Read and write. DigitalMicrograph (Gatan Microscopy Suite) stores a tree of tagged
values; the images are data arrays under `ImageList`. DM3 uses 32-bit sizes, DM4 (GMS 2 and later)
64-bit sizes and a byte length per entry.

## Provenance

- **Rung 4, public description:** C. Boothroyd, *Digital Micrograph file format*
  (https://personal.ntu.edu.sg/cbb/info/dmformat/index.html), the source of the tag file layout:
  header, groups, `%%%%` tags, info arrays, simple/struct/array encodings and the ImageList tree.
- **Rung 1, BSD option of a joint BSD/GPL licence:** EMAN2 `libEM/io/dm4io.h` / `dm4io.cpp`. Taken
  from it: the image `DataType` codes and names. See `THIRD-PARTY-NOTICE.DigitalMicrograph.txt`.
- **Rung 2, oracle only:** RosettaSciIO (GPL-3.0) and ncempy (GPL-3.0). No code was taken. The
  packed-complex layout (types 27/28: rows of width / 2 + 1 values from the centre column) was
  confirmed by reading RosettaSciIO's unpacking, not copied; this reader shows its magnitude
  mirrored rather than unpacking it.

## Layout

```
int32 BE version (3 | 4)    DM3: uint32 BE root length | DM4: uint64 BE root length    int32 BE byte order (1 = little)
root group: uint8 sorted, uint8 open, count (uint32 BE | uint64 BE)
entry: uint8 kind (0x14 group, 0x15 tag, 0 end), uint16 BE name length, name, [DM4: uint64 BE entry length]
  group: sorted, open, count, entries
  tag:   "%%%%", info count, info[] (int32 BE | int64 BE), value in the file's byte order
end: eight zero bytes
```

Info arrays: a simple value `[type]`; a string `[18, length]`; a struct `[15, 0, n, (0, type) * n]`;
an array `[20, type, count]` or `[20, 15, 0, n, (0, type) * n, count]`. Types: 2 int16, 3 int32,
4 uint16, 5 uint32, 6 float32, 7 float64, 8 bool, 9 char, 10 int8, 11 int64, 12 uint64.

Each `ImageList` entry holds `ImageData { Data, DataType, Dimensions { uint32... }, PixelDepth,
Calibrations { Brightness, Dimension [ { Origin, Scale, Units } ] } }` and a `Name`. The entry named
by `Thumbnails[*]:ImageIndex` is the thumbnail.

## Mapping to pictures

Every 2-D plane of every image that is not the thumbnail is a page (a spectrum is one row, a stack
or spectrum image one page per plane). `Images[i].Samples` keeps the exact data, little-endian.

| DataType | Page |
|---|---|
| 6 uint8, 14 binary | Gray8 (binary as 0/255) |
| 9 int8 | Gray8 offset by 128 |
| 1 int16, 10 uint16 | Gray16 (int16 offset by 32768) |
| 2 float32, 7 int32, 11 uint32, 12 float64 | GrayF32, values kept |
| 3, 13 complex | GrayF32 magnitude |
| 27, 28 packed complex | GrayF32 magnitude, each stored half-row mirrored about the centre |
| 8 RGB, 23 RGBA | Rgb24 / Rgba32 from B, G, R, A bytes (alpha only for 23 when it is not all zero) |

## Writer

`ToBytes` serialises the tag tree as DM3 or DM4 (`Version`), little-endian. `FromRawImage` builds
a minimal tree: `ImageList` with one image (`ImageData` with `Calibrations`, `Data`, `DataType`,
`Dimensions`, `PixelDepth`; `ImageTags`; `Name`). Gray8 becomes uint8, Gray16 uint16, the grey float
formats float32, everything else RGB (type 8). A file read in keeps its whole tree, so tags this
package does not know survive a round trip.

## Refused, by name

- DataType 5 (old packed complex of DM2), 4 (obsolete) and unknown codes.
- Writing packed complex (27/28).
- Tag groups nested deeper than 64, info arrays longer than 4096 entries, a group of more than
  100000 entries in the header check.

Every count and length is checked against the bytes that remain before anything is allocated, and
`Data` must hold exactly the bytes the dimensions and type require.

## Detection

No magic number: `MatchesSignature` checks the version (3 or 4), the byte-order flag (0/1), the root
flags, a plausible entry count and that the first entry is a group or tag with a short name.

## Verification

- **RosettaSciIO 0.16.0** on the 110 DigitalMicrograph test files of its repository (1-D, 2-D,
  3-D and 4-D, every data type, DM3 and DM4): the SHA-256 of every signal's samples matches this
  reader's `Samples` (the packed-complex files are only decoded). The rows are embedded in
  `DigitalMicrographCorpusTests` (explicit; set `DM_CORPUS`).
- **Writer output:** 7x5 pictures in Gray8, Gray16, GrayF32, Rgb24, Rgb48 and Rgba32 written by this writer were read back by RosettaSciIO 0.16.0
  (DM3 and DM4): every pixel matches, Rgb48 as its high bytes (DM colour is 8-bit) and Rgba32 without
  alpha. Bio-Formats 9.0.0 bfconvert reads the grey ones (Gray8/16/F32) exactly; it returns colour images
  as packed 32-bit values rather than channels. ncempy reads the grey files and refuses colour
  (DataType 8) in its own code; DigitalMicrograph itself was not run.

## Unverified

- Gatan Microscopy Suite itself did not open this writer's files.
- Big-endian files: only the hand-built test file; no real big-endian sample was available.

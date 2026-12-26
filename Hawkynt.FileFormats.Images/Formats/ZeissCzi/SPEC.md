# Carl Zeiss CZI (`.czi`)

Issue #711. Read and write. CZI is the native format of Zeiss ZEN: a file of ZISRAW segments
holding sub-blocks (tiles of image planes), a sub-block directory, XML metadata and attachments.

## Provenance

- **Rung 1, converted:** czifile 2019.7.2.3 (C. Gohlke, BSD-3-Clause): the segment header, the file
  header, metadata, sub-block and directory segments, `DirectoryEntryDV`, `DimensionEntryDV1`, the
  pixel type and compression codes, and the blue-first order of colour samples. See
  `THIRD-PARTY-NOTICE.ZeissCzi.txt`.
- **Rung 1, LGPL-3.0:** libCZI (ZEISS) for the zstd modes: 5 is a bare zstd frame, 6 ("zstd1") a
  small header (its size first; size 3 holds chunk type 1 whose bit 0 asks for hi/lo byte packing)
  before the frame. Hi/lo packing was confirmed on files libCZI wrote: the first half holds every
  16-bit sample's low byte, the second half the high bytes. No libCZI code was copied.
- **Rung 4:** the ZISRAW layout is also described in Zeiss' public CZI specification; it was not
  needed beyond czifile and libCZI.

## Layout

```
segment: char[16] id, int64 allocated, int64 used, data (allocated bytes, 32-byte aligned)
ZISRAWFILE (at 0): int32 major (1), minor, 2 reserved, GUID primary, GUID file, int32 file part,
            int64 directory position, int64 metadata position, int32 update pending,
            int64 attachment directory position
ZISRAWMETADATA: int32 XML size, int32 attachment size, 248 spare, UTF-8 XML (ImageDocument)
ZISRAWDIRECTORY: int32 count, 124 reserved, DV entries
DV entry: "DV", int32 pixel type, int64 file position, int32 file part, int32 compression,
          uint8 pyramid type, 5 reserved, int32 dimension count, dimensions (char[4] name,
          int32 start, int32 size, float start coordinate, int32 stored size)
ZISRAWSUBBLOCK: int32 metadata size, int32 attachment size, int64 data size, DV entry, padding to
          256 bytes, metadata XML, data, attachments
```

Pixel types: 0 Gray8, 1 Gray16, 2 Gray32Float, 3 Bgr24, 4 Bgr48, 8 Bgr96Float, 9 Bgra32,
10 Gray64ComplexFloat, 11 Bgr192ComplexFloat, 12 Gray32, 13 Gray64. Compression: 0 none, 1 JPEG,
2 LZW, 4 JPEG XR, 5 zstd, 6 zstd1.

## Mapping to pictures

Pages are planes composed from the full-resolution sub-blocks (stored size equal to size in X and
Y; pyramid levels are skipped). Each combination of the dimensions other than X, Y and M is a page,
the first listed in a directory entry varying fastest. A page spans the bounding box of all
full-resolution sub-blocks; mosaic tiles are placed at their X/Y start, higher M on top; uncovered
pixels stay zero. Gray8/Gray16 come out as Gray8/Gray16 (values kept), Gray32Float, Gray32 and
Gray64 as GrayF32, Gray64ComplexFloat as its GrayF32 magnitude; Bgr24, Bgr48, Bgr96Float and Bgra32
as Rgb24, Rgb48, RgbF32 and Rgba32.

## Writer

Writes the layout libCZI writes: a 512-byte file header segment, one uncompressed sub-block, a
metadata segment (a minimal ImageDocument with the sizes and pixel type, unless the file carries
its own XML) and the directory, every segment 32-byte aligned. A file read in is written back with
all its sub-blocks, compressed ones as they were. `FromRawImage` keeps Gray8, Gray16, GrayF32,
Rgb24, Rgb48, RgbF32 and Rgba32; other formats are converted to the nearest of these.

## Refused, by name

- Bgr192ComplexFloat; mixed pixel types in one file; unknown pixel types.
- Compression codes other than 0, 1, 2, 4, 5 and 6 (the camera-specific 100+ RAW modes).
- Versions other than 1.x; file parts other than 0 of a multi-file document.
- Pages larger than 256 MiB (a mosaic's bounding box); tiles whose data cannot hold or expand to
  their stated size (zstd 32768:1, LZW 2731:1), checked for every tile of a page before the page
  is allocated.

Every segment position and size is checked against the file before it is read.

## Verification

- **libCZI (pylibCZIrw 7.0.0)** wrote 21 synthetic files: Gray8, Gray16, Gray32Float, Bgr24 and
  Bgr48, each uncompressed, zstd0, zstd1 and zstd1 with hi/lo packing, and a 2-channel, 3-Z,
  2-tile mosaic. Seven are embedded in the tests and checked sample by sample against the
  generator formula.
- **imagecodecs** encoded the data of four more single-sub-block files (TIFF LZW via libtiff,
  lossless JPEG XR via jxrlib, JPEG quality 95 via libjpeg-turbo); the LZW and JPEG XR pages match
  the source exactly, the JPEG page lies within 6 of it (libjpeg-turbo's own decode within 5).
  czifile 2019.7.2.3 is no LZW oracle: it misdecodes the LZW files.
- **czifile 2019.7.2.3** on `Plate1-Blue-A-02-Scene-1-P2-E1-01.czi` (OME sample data; 672x512
  uint16, 3 channels, 21 Z): the SHA-256 of all 63 pages matches (explicit `ZeissCziCorpusTests`,
  set `CZI_CORPUS`).
- **Writer output:** 7x5 pictures in Gray8, Gray16, GrayF32, Rgb24, Rgb48 and Rgba32 written by this writer were read back by czifile 2019.7.2.3,
  pylibCZIrw 7.0.0 (libCZI) and Bio-Formats 9.0.0 bfconvert: every pixel matches. Rgba32 is written as
  Bgra32, which czifile and Bio-Formats read; pylibCZIrw refuses that pixel type in its own wrapper.
  ZEN itself was not run.

## Unverified

- JPEG, JPEG XR and LZW sub-blocks are checked only on files built here (see Verification); no ZEN
  file with them was available. Colour JPEG XR sub-blocks: whether ZEN stores them as BGR or RGB is
  unverified; they are taken as decoded, without a channel swap, as czifile does.
- ZEN itself did not open this writer's files.

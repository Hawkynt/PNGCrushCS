# Nikon NIS-Elements ND2 (`.nd2`)

Issue #709. Read and write. ND2 is the native format of Nikon NIS-Elements. Version 3 files
(NIS-Elements 4 and later; also 2.x/3.x files saved as "Ver3.0") are chunk files: every chunk has a
magic, a name and data, and a chunk map at the end lists them by name. This package reads and
writes version 3.0. The JPEG 2000 based files of the first NIS-Elements versions and version 2.x
(XML attributes) are refused by name.

## Provenance

- **Rung 1, converted:** the `nd2` package 0.12.1 (T. Lambert, BSD-3-Clause), from `_chunk_decode.py`,
  `_clx_lite.py`, `_parse.py`, `modern_reader.py`: the chunk header, signatures, chunk map, the
  CLX Lite variant encoding, the image attributes, the frame chunks and their 8-byte timestamp,
  zlib for "lossless" frames. See `THIRD-PARTY-NOTICE.Nd2.txt`.
- **Rung 1, MIT, not used:** nd2-rs was not needed once the Python package covered the layout.
- **Rung 2, oracle only:** Bio-Formats `NativeND2Reader` (GPL). Not consulted for code.

## Layout

```
chunk:  uint32 0x0ABECEDA, uint32 name length, uint64 data length, name (padded), data
first:  name "ND2 FILE SIGNATURE CHUNK NAME01!" (32), data "Ver3.0" padded to 64
frames: "ImageDataSeq|<n>!", name padded to 4072 bytes so that header + name + 8-byte timestamp
        end on a 4 KiB boundary; then height × uiWidthBytes of pixels (or a zlib stream)
attributes: "ImageAttributesLV!" (CLX Lite: SLxImageAttributes { uiWidth, uiWidthBytes, uiHeight,
        uiComp, uiBpcInMemory, uiBpcSignificant, uiSequenceCount, eCompression, ... })
channels: "ImageMetadataSeqLV|0!" (SLxPictureMetadata.sPicturePlanes.uiCount)
chunk map: chunk "ND2 FILEMAP SIGNATURE NAME 0001!" listing name, uint64 offset, uint64 size per
        chunk, then "ND2 CHUNK MAP SIGNATURE 0000001!" and the map's offset: the file's last 40 bytes
```

CLX Lite records: type byte, name length in UTF-16 units (with terminator), UTF-16 name, value.
Types 1 bool, 2 int32, 3 uint32, 4 int64, 5 uint64, 6 double, 7 pointer, 8 UTF-16 string, 9 byte
array (uint64 size), 11 level (uint32 count, uint64 length from the record start, items, then one
uint64 offset per item), 76 a zlib-compressed remainder.

## Mapping to pictures

A frame holds every channel of one acquisition point, samples interleaved as height × width ×
components. Frames are taken in chunk index order (the experiment loops that name them T, P, Z
stay in the metadata). Each frame is one page per channel; a channel of three components is one RGB
page. 8-bit samples come out as Gray8/Rgb24, 16-bit as Gray16/Rgb48 with the stored value kept
(12-bit cameras stay 0..4095), 32-bit float as GrayF32. Row padding (`uiWidthBytes`) is honoured.

## Writer

Writes one frame per picture, uncompressed (or zlib when `IsCompressed` is set): signature chunk,
`ImageDataSeq|0!`, `ImageAttributesLV!`, `ImageMetadataSeqLV|0!` and the chunk map, chunks aligned to
4 KiB like NIS-Elements. Gray8, Gray16 and GrayF32 are one channel; Rgb24 and Rgb48 one channel of
three components; other formats are converted to the nearest (alpha is not stored). The level
offset tables are written in item order; NIS-Elements writes them sorted by name, which no reader
consulted here uses.

## Refused, by name

- JPEG 2000 based ND2 (JP2 signature box first): NIS-Elements before 3.0. Their codestreams are
  16-bit reversible Kakadu ones. The package's JPEG 2000 decoder decodes all ten frames of the one
  sample available (`aryeh_but3_cont200-1.nd2`) bit for bit as OpenJPEG 2.5.4 does; the empty plane
  first seen came from clamping the decoder's planes without the DC level shift (they hold values
  before it). The frame and metadata mapping is not written yet, so these files stay refused.
- Version 2.x files, whose attributes are XML (`ImageAttributes!`).
- Lossy (JPEG) compressed frames (`eCompression` 1).

Every chunk is bounds-checked against the file; a frame must hold `uiWidthBytes × height` bytes
(compressed frames at least 1/1032 of that) before it is decoded; attribute values beyond
2^20 × 2^20 pixels or 1024 components are refused.

## Verification

- **nd2 0.12.1** on 38 version 3 test files of the nd2 repository (mono, 2 to 4 channels, RGB,
  two RGB channels, lossless zlib, padded rows, jagged experiments, binary layers): the SHA-256 of
  every page matches (explicit `Nd2CorpusTests`, set `ND2_CORPUS`).
- **Writer output:** 7x5 pictures in Gray8, Gray16, GrayF32, Rgb24, Rgb48 and Rgba32 written by this writer were read back by nd2 0.12.1 and
  Bio-Formats 9.0.0 bfconvert: nd2 matches every pixel (alpha dropped). Rows are padded to four
  bytes as in every NIS-Elements file seen; with that, Bio-Formats matches too, except the 7-pixel-wide
  Gray8 picture, whose rows it reads at a 10-byte stride (it does not use `uiWidthBytes`). No
  NIS-Elements file with such a width was available to settle which layout NIS writes;
  NIS-Elements itself was not run.

## Unverified

- NIS-Elements itself did not open this writer's files.

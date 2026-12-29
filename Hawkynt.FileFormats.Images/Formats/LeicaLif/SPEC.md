# Leica LIF, LOF, XLEF, XLCF and XLIF (`.lif`, `.lof`, `.xlef`, `.xlcf`, `.xlif`)

Issue #707. Read and write. LIF is the container Leica LAS X (and LAS AF) saves projects in: a
UTF-16 XML header describing a tree of elements, followed by one memory block per element. LOF is
the single-element "object file". XLEF projects spread the same over many files: XLEF and XLCF are
folders, XLIF describes one image, and its samples are in a LOF or in pictures of other formats.

## Provenance

- **Rung 1, converted:** liffile 2026.2.16, projects and float16 from 2026.12.12 (C. Gohlke, BSD-3-Clause). Taken from it: the header and
  memory block layouts (version 1 and 2), the LOF layout and the bare-`<Data>` wrapper for old LOF
  files, the `DimensionDescription` / `ChannelDescription` attributes, `Resolution` to sample size,
  the `DimID` and `ChannelTag` codes, the element tree walk, times, tiles, references and memory frames. See
  `THIRD-PARTY-NOTICE.LeicaLif.txt`.
- **Rung 2, oracle only:** readlif (GPL-3.0) and Bio-Formats `LIFReader` (GPL-2.0-or-later). No code
  was taken; readlif's test files were read as samples. That JPEG frames of deeper images hold the
  upper 8 bits is known from Bio-Formats' behaviour only.

## Layout

```
LIF:  uint32 0x70, uint32 size (= 2 * n + 5), uint8 0x2A, uint32 n, UTF-16LE XML (n characters)
      memory blocks: uint32 0x70, uint32 (14 + 2 * id length), uint8 0x2A,
                     uint32 (version 1) | uint64 (version 2) data size, uint8 0x2A,
                     uint32 id length, UTF-16LE id ("MemBlock_86"), data
LOF:  the same header block holding "LMS_Object_File"; 0x2A, uint32 version, 0x2A, uint32 version;
      0x2A, uint64 size, the single memory block; then a header block with the XML.
```

The XML root `LMSDataContainerHeader Version="1|2"` holds `Element`s, nested through `Children`.
An image element has `Data/Image/ImageDescription` with `Channels/ChannelDescription` (`DataType` 0
unsigned / 1 float, `Resolution` bits, `ChannelTag` 0 grey / 1 red / 2 green / 3 blue, `BytesInc`)
and `Dimensions/DimensionDescription` (`DimID` 1 X, 2 Y, 3 Z, 4 T, 5 emission λ, 9 excitation λ,
10 mosaic tile, ...; `NumberOfElements`, `BytesInc`), and `Memory MemoryBlockID=`.

The 32-bit field of a memory block is the length of the rest of its header; version 1 therefore has 10 + 2 × id length.

## Projects

```mermaid
flowchart LR
  XLEF -->|Children/Reference File| XLIF
  XLEF -->|Children/Reference File| XLCF
  XLCF -->|Children/Reference File| XLIF
  XLIF -->|Memory/Block File| LOF
  XLIF -->|Memory/Frame File, Offset, Size| P[TIFF, PNG, BMP or JPEG, a plane each]
  XLIF -->|Memory/Frame File| M[one TIFF of many pages]
```

All of them are XML (UTF-8 or UTF-16) with the root element of a LIF. Paths are percent-encoded, may use
backslashes and start from the folder of the file they stand in; absolute ones are not followed. `Offset` is the
place of a plane in the memory block the description speaks of, and the pages of one TIFF are in the order of that
memory. All samples are put together to that block, so an image reads alike however it was saved. JPEG frames of 9
to 16-bit images are shifted up by the bits above 8. Images with a missing file are left out and the file is named by
`MissingFiles`; planes that do not cover the image exactly are refused.

## Mapping to pictures

Each image element is a stack of planes of X by Y; a line scan without Y (XZ, XT) takes its rows
from the first axis after X. The other axes make the planes, the first listed varying fastest. Each
plane is one page per channel; a red, a green and a blue channel of one type in a row are one RGB
page. A mosaic is one page per tile, not stitched; `Tiles` has the places, `TimeStamps` the times. A sample's address is the sum of index × `BytesInc` over the axes plus
the channel's `BytesInc`, so planar, interleaved and padded layouts read alike.

| Samples | Page |
|---|---|
| 1 to 8 bits | Gray8 |
| 9 to 16 bits | Gray16, the stored value kept (12-bit data stays 0..4095) |
| 16-bit float, 32-bit unsigned or float, 64-bit | GrayF32, values kept |
| RGB triple, 8 / 16 bits | Rgb24 / Rgb48 |

Images whose memory block is empty (stopped recordings) are left out. Pages carry name, table, dye, bits per sample,
size and place as `Leica.` text entries, which a picture written as a Leica file takes back.

## Writer

A file that was read is written with its own XML and blocks, so it comes back byte for byte. Otherwise the header is
made: LIF version 2 with a root element `Collection` and one child per image; LOF for one image; or, by
`LeicaLifWriter.ToProject`, XLEF/XLCF with an XLIF and a LOF per image, or XLIF with one LOF. An image that was read
keeps its description, attachments too. The extension picks the kind.

`FromRawImage` makes one image: Gray8, Gray16 or GrayF32 as one channel, Rgb24 or Rgb48 as an interleaved red,
green and blue channel; other formats are converted to the nearest of these (alpha is not stored).

## Refused, by name

- Channels of `DataType` other than 0/1, resolutions above 64 bits, float channels of other than 16, 32
  or 64 bits, samples that do not begin with a byte (`BitInc`), RGB wider than 16 bits.
- Header versions other than 1 and 2, files over 2 GB, and LIFEXT files.
- FLIM (`SingleMoleculeDetection`) elements are not images here; their blocks are kept, not shown.

Every image's strides are checked against its memory block before decoding: the last addressed
sample and the product of the dimensions must fit in the block, so no description can outgrow the
file. XML that nests deeper than 256 levels, and more than 32 project files that name each other in a row, are refused.

## Detection

`.lif` is shared with Homeworld's LIF texture format (`Lif ` magic). Leica files are recognised by
their header block: 0x70, a size equal to 2 × length + 5, 0x2A and a UTF-16 text starting with `<`
or `L`; projects by XML that opens with `LMSDataContainerHeader`.

## Verification

- **Real files:** 67 images of 17 files (readlif's tests and 13 Zenodo records: 8 and 16 bits, colour, padded rows)
  equal liffile 2026.12.12 in every sample; all 17 are written back byte for byte.
- **Made-up files** (`Fixtures/`, for what no real file at hand has): equal liffile, and Bio-Formats 9.0.0 where
  `Fixtures/README.txt` says so.
- **Writer:** Gray8, Gray16, GrayF32, Rgb24 and Rgb48 as LIF, LOF, XLIF and XLEF are read back by liffile and
  Bio-Formats with every sample. Colour is written blue, green, red with channel tags 3, 2, 1, as LAS X does.

## Unverified

- No real version 1 file, mosaic or XLEF project was at hand; these rest on the made-up files and both tools.
- 12-bit samples from JPEG frames: no tool here reads them.
- LAS X itself did not open this writer's files.

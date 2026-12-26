# Leica LIF / LOF (`.lif`, `.lof`)

Issue #707. Read and write. LIF is the container Leica LAS X (and LAS AF) saves projects in: a
UTF-16 XML header describing a tree of elements, followed by one memory block per element. LOF is
the single-element "object file" LAS X writes beside XLIF/XLEF documents.

## Provenance

- **Rung 1, converted:** liffile 2026.2.16 (C. Gohlke, BSD-3-Clause). Taken from it: the header and
  memory block layouts (version 1 and 2), the LOF layout and the bare-`<Data>` wrapper for old LOF
  files, the `DimensionDescription` / `ChannelDescription` attributes, `Resolution` to sample size,
  the `DimID` and `ChannelTag` codes and the element tree walk. See
  `THIRD-PARTY-NOTICE.LeicaLif.txt`.
- **Rung 2, oracle only:** readlif (GPL-3.0) and Bio-Formats `LIFReader` (GPL-2.0-or-later). No code
  was taken; readlif's test files were read as samples.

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

## Mapping to pictures

Each image element is a stack of planes of X by Y; a line scan without Y (XZ, XT) takes its rows
from the first axis after X. The other axes make the planes, the first listed varying fastest. Each
plane is one page per channel, or one RGB page when the channels are exactly a red, a green and a
blue channel of one type. A sample's address is the sum of index × `BytesInc` over the axes plus
the channel's `BytesInc`, so planar, interleaved and padded layouts read alike.

| Samples | Page |
|---|---|
| 1 to 8 bits | Gray8 |
| 9 to 16 bits | Gray16, the stored value kept (12-bit data stays 0..4095) |
| 32-bit unsigned or float, 64-bit | GrayF32, values kept |
| RGB triple, 8 / 16 bits | Rgb24 / Rgb48 |

## Writer

Writes LIF version 2: a root element `Collection` with an empty memory block, and one child
element per image with its channel and dimension descriptions and memory block. `FromRawImage`
makes one image: Gray8, Gray16 or GrayF32 as one channel, Rgb24 or Rgb48 as an interleaved red,
green and blue channel; other formats are converted to the nearest of these (alpha is not stored).
The block header's 32-bit field is written as LAS X writes it (14 + 2 × id length).

## Refused, by name

- Channels of `DataType` other than 0/1, resolutions above 64 bits, float channels of other than 32
  or 64 bits.
- Header versions other than 1 and 2. XLIF/XLEF/XLCF (XML files referring to other files) and LOF
  frames in external files are not claimed.
- FLIM (`SingleMoleculeDetection`) elements are not images here and are skipped.

Every image's strides are checked against its memory block before decoding: the last addressed
sample and the product of the dimensions must fit in the block, so no description can outgrow the
file.

## Detection

`.lif` is shared with Homeworld's LIF texture format (`Lif ` magic). Leica files are recognised by
their header block: 0x70, a size equal to 2 × length + 5, 0x2A and a UTF-16 text starting with `<`
or `L`. Neither format's signature matches the other's files.

## Verification

- **liffile 2026.2.16** on `PR2729_frameOrderCombinedScanTypes.lif` (OME sample data) and readlif's
  test files `LeicaLASX_wavelength-sweep_example.lif`, `new_lasx.lif`, `xyzt-example.lif`,
  `xz-example.lif`: 9 images, 697 pages; the SHA-256 of every page matches (explicit
  `LeicaLifCorpusTests`, set `LIF_CORPUS`).
- **Writer output:** 7x5 pictures in Gray8, Gray16, GrayF32, Rgb24, Rgb48 and Rgba32 written by this writer were read back by liffile 2026.2.16 and
  Bio-Formats 9.0.0 bfconvert: every pixel matches (alpha dropped). Colour is written blue, green, red
  with channel tags 3, 2, 1 because Bio-Formats assumes that order for LIF RGB images; LAS X itself
  was not run.

## Unverified

- All available real files hold 8-bit samples; 12/16-bit, float and RGB pages are covered by
  synthetic files only.
- LAS X itself did not open this writer's files.

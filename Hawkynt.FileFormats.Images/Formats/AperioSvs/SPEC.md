# Aperio SVS whole-slide image (`.svs`)

Aperio's ScanScope slide format: a TIFF (or BigTIFF) holding a tiled image pyramid of a scanned glass
slide plus a few small pictures. Issue #703.

## Layout

| Directory | Tiled | Role | How it is recognised |
|-----------|-------|------|----------------------|
| 0 | yes | baseline, full resolution | first in the chain; its ImageDescription starts with `Aperio` |
| 1 | no | thumbnail | first stripped directory after the baseline that is neither label nor macro |
| 2 … | yes | reduced pyramid levels (usually ÷4 each) | every further tiled directory |
| … | no | label | NewSubfileType = 1, or description line 2 starting `label` |
| … | no | macro | NewSubfileType = 9, or description line 2 starting `macro` |

Any other stripped directory is reported as `Other`.

ImageDescription of the baseline:

```
Aperio Image Library v10.0.50\r\n
16000x17597 [0,100 15374x17497] (256x256) J2K/YUV16 Q=70|AppMag = 40|MPP = 0.2498|...
```

The first `|`-separated field is the library line and, after a line break, a summary (scan size,
region, tile size, codec). Every further field is `key = value`. These are exposed in file order as
`Properties` (OpenSlide's `aperio.*` properties). `MPP` becomes `MicronsPerPixel` and `AppMag`
becomes `ApparentMagnification`.

Tile codecs seen in Aperio files, all decoded by the shared TIFF decoder:

* 7, JPEG, with or without shared JPEGTables. Aperio writes PhotometricInterpretation = RGB over
  JPEG streams that have no JFIF or Adobe marker, component ids 0, 1, 2 and 2x2 sampling of the first
  component. OpenSlide 4.0.1 and tifffile both honour the tag and return the components unconverted,
  and so does this reader, through the plain TIFF decoder. A libjpeg-style guess (no marker plus ids
  other than `R`,`G`,`B` means YCbCr) was tried and produced colours that differ from both oracles by
  a mean of about 50, so it is not applied.
* 33003, JPEG 2000 YCbCr without the codestream's MCT (4:2:2 per SIZ XRsiz = 2 in the sample). Chroma
  is upsampled by repetition and converted with full-range BT.601.
* 33005, JPEG 2000 RGB with the codestream's reversible or irreversible MCT.
* 5 (LZW) for labels, 1 (none) and others: whatever the TIFF decoder reads.

## Reader

`AperioSvsReader.FromSpan` classifies the directories and decodes nothing. Then:

* `ToRawImage(file)` decodes the largest pyramid level whose raster fits in `MaxRasterBytes`
  (256 MiB). If no level fits, it decodes the thumbnail. A real baseline is often close to a
  gigabyte of RGB.
* `Decode(image)` decodes one directory and refuses one larger than `MaxRasterBytes`.
* `DecodeRegion(level, x, y, w, h)` decodes a rectangle of a level and reads only the tiles it
  covers. The TIFF decoder gained an internal region parameter for this.
* `IMultiImageFileFormat` exposes every directory in file order.

## Writer

`AperioSvsWriter.ToBytes(RawImage, compression, quality, tileSize, label, macro, properties)` writes
Aperio's directory order:

* a tiled baseline;
* an LZW thumbnail of at most 768 px on the long side, area-averaged;
* further tiled levels, each a quarter of the previous one per side (4 × 4 area average), while the
  shorter side still spans a tile;
* an optional LZW label (NewSubfileType 1) and macro (NewSubfileType 9).

Each directory carries the description Aperio writes for its role (`… -> WxH`, `label WxH`,
`macro WxH`). Tile codecs: `Jpeg2000Rgb` (33005, reversible 5/3 with RCT, lossless; the default),
`Jpeg` (7, baseline 4:2:0, written with PhotometricInterpretation YCbCr and YCbCrSubSampling 2,2 so
plain TIFF readers convert it too), `Lzw`, `None`. The library line is `Aperio Image Library
(Hawkynt.FileFormats.Images)`. Its `Aperio` prefix is what readers detect.

`ToBytes(AperioSvsFile)` returns the bytes as read, so read-then-write keeps every level and codec.
`Reencode` writes a read slide again with another codec, keeping properties, label and macro. It
needs a baseline within `MaxRasterBytes`. The output is classic TIFF and is limited to 4 GiB.

## Detection

Signature, priority 20 (before TIFF's 100): a classic or BigTIFF header whose first directory has
TileWidth and an ASCII ImageDescription starting `Aperio`. When the first directory or its
description lies beyond the bytes inspected, the answer is "unknown" and plain TIFF keeps the file.
This is common, because Aperio and this writer put the directory after the tiles. Only `.svs` is
claimed by extension, and no other format uses it. Plain tiled or stripped TIFFs are not claimed.

## Sources (rungs per AGENTS.md)

* Rung 3: Aperio, "Digital Slides and Third-Party Data Interchange" (the SVS section: image order,
  TIFF with no proprietary extensions).
* Rung 4: OpenSlide's Aperio format page (detection, IFD roles, 33003/33005 meanings, NewSubfileType
  of label and macro, property names).
* Rung 1, used as reference only (no code converted): OpenSlide `openslide-vendor-aperio.c`
  (LGPL-2.1) and tifffile's SVS series parser (BSD-3-Clause). The role logic is short enough to
  restate from the format description, and every codec it needs was already in the TIFF decoder.

## Verification

Local comparisons, not in CI, because the samples are too large to commit. OpenSlide 4.0.1
(openslide-bin) and tifffile 2026.12 with imagecodecs on OpenSlide's Aperio test data (CC0:
CMU-1-Small-Region.svs, CMU-1-JP2K-33005.svs; JP2K-33003-1.svs is not marked CC0 and was used
locally only). Results are in the commit body and the test notes. In CI, the synthetic tests cover
every writer codec, the pyramid, the roles, regions, detection, refusal of foreign, truncated and
absurd input, and an Aperio-style JPEG tile with an RGB photometric.

## Refused or not done

* Grey, palette, 16-bit and planar levels: only 8-bit RGB, RGBA and grey are mapped to `RawImage`.
* BigTIFF output: the writer emits classic TIFF only. BigTIFF slides are read.
* Aperio's private codecs other than 33003/33005 (none are known to be in use).
* `.afi` fluorescence sets and the ImageScope annotation XML are separate files and not read.
* Not verified: BigTIFF SVS input (no sample), and slides with a stripped baseline (not Aperio).

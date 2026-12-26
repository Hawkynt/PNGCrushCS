# KOLOR Raw (KRO) version 1

## Container

A single uncompressed top-left-origin raster. All four header integers and all
multi-byte samples are big-endian. There is no alignment or row padding.

| Offset | Length | Field |
| --- | --- | --- |
| 0 | 4 | ASCII `KRO`, version byte 1 (GDAL also accepts lowercase magic) |
| 4 | 4 | Width |
| 8 | 4 | Height |
| 12 | 4 | Bits per component: 8 (unsigned), 16 (unsigned), 32 (IEEE 754 binary32) |
| 16 | 4 | Number of components, positive |
| 20 | width × height × channels × depth / 8 | Pixel-interleaved samples, left to right, then top to bottom |

Dimensions and channel count must be positive and fit signed 32-bit integers;
the complete raster and header must fit a managed byte array. Size arithmetic
must reject overflow before allocation. The payload must be present in full.
Trailing bytes are ignored, as in GDAL. There is no compression, frame table,
palette, embedded georeferencing, CRS, EXIF, ICC or other metadata. GDAL's PAM
sidecar metadata is not part of the KRO container.

## Domain and conversion

The file model holds the complete pixel-interleaved payload in wire order for
any positive channel count. Reading and writing preserve all sample bits,
including binary32 negative values, HDR, signed zero, infinity and NaN payloads.
The writer always emits uppercase magic and version 1.

The generic image model represents 1, 2, 3 and 4 components as grey, grey-alpha,
RGB and RGBA respectively (grey/alpha interpretation is a viewing convention
for the otherwise unnamed first two layouts). Integer samples are in the
generic model's existing byte order (8-bit or big-endian 16-bit); binary32
samples are converted to its little-endian order without numeric conversion.
Layouts with more than four components remain losslessly accessible through
the KRO file model but cannot be represented by `RawImage`; conversion refuses
them rather than discarding bands. Other generic pixel formats are converted
through existing pixel conversion facilities before encoding.

## Observable behaviour

- Given a valid header and payload at any supported depth, when read and written,
  then dimensions, band count and every sample are preserved.
- Given a 1–4-channel native generic image, when encoded, decoded and converted,
  then both its pixel format and all sample bits are preserved.
- Given a valid header alone, when information is requested, then dimensions,
  bits per pixel, colour mode, no compression and one frame are reported.
- Given foreign magic, an unsupported version/depth, zero or oversized fields,
  or a truncated raster, when decoding, then an invalid-data error is returned.
- Given PNG, JPEG or BMP content named .kro, when detected, then the original
  content format wins.
- Given a normal RGB/RGBA picture, when converted through the viewer to KRO
  and back into PNG/TIFF, then the visible pixels are unchanged.
- Given GDAL installed, when GDAL translates KRO to raw band data or creates
  KRO from that data, then the independent reader/writer agrees sample for sample.

## Provenance

Sourcing rung 1: GDAL's MIT-licensed
[krodataset.cpp](https://github.com/OSGeo/gdal/blob/master/frmts/raw/krodataset.cpp)
(2014, Even Rouault), converted to managed C# using the existing image contracts.
See also [GDAL driver documentation](https://gdal.org/en/stable/drivers/raster/kro.html)
and [Paul Bourke's format description](https://paulbourke.net/dataformats/kro/).
The public dexvert sample has no stated redistribution licence, so tests construct
independent small files and offer an optional GDAL comparison instead.

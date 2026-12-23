# PFS — Portable Floatmap Stream (`.pfs`)

Issue #573. Read and write. PFS is the frame stream that the pfstools programs pipe to each other.
Each frame is a text header followed by planes of 32-bit floats. A stream holds any number of frames
back to back.

## Provenance

- **Rung 1, specification:** pfstools "pfs format specification" version 1.6 (Mantiuk, Krawczyk):
  the header grammar, the limits, the channel and tag names, and the little-endian planar data.
- **Rung 1, converted constants:** pfstools `src/pfs/colorspace.cpp` (LGPL-2.1-or-later):
  `rgb2xyzD65Mat` and `xyz2rgbD65Mat`, copied exactly. See `THIRD-PARTY-NOTICE.Pfs.txt`.
- **Oracle:** pfstools 2.2.0 `pfsinpfm` and `pfsoutpfm`, built from source. A 3 x 2 PFM went
  through both. The captured stream and the RGB floats are committed as test vectors in `PfsTests`.

## Layout

```
PFS1\n
<width> <height>\n             1..65535 each
<channelCount>\n               0..1024
<tagCount>\n                   frame tags, 0..1024
name=value\n ...               each line at most 1023 characters
then per channel:
<name>\n                       at most 32 characters
<tagCount>\n name=value\n ...
ENDH                           no line feed
channelCount planes of width*height little-endian float32, row-major, top row first
```

Further frames follow directly with `PFS1`. The reader checks every count and the stated plane size
against the remaining bytes before it allocates anything.

## Mapping to pictures

- Each frame is one image of `IMultiImageFileFormat`.
- If a frame has `X`, `Y` and `Z`, they are converted to RGB with `xyz2rgbD65Mat` (as `pfsoutpfm`
  does), giving `RgbF32`, or `RgbaF32` when there is an `ALPHA` channel.
- A frame with only `Y` is `GrayF32`, or `GrayAlphaF32` with `ALPHA`.
- Any other frame shows its first channel as grey.
- `LUMINANCE=DISPLAY` frames are marked sRGB. Everything else is marked linear. The values are not
  clamped.
- Writer: float pictures get `LUMINANCE=RELATIVE`, as `pfsinpfm` writes. Integer pictures get
  `LUMINANCE=DISPLAY`, `WHITE_Y=1` and `BITDEPTH`, as `pfsinppm` writes. Colour is written as XYZ
  through `rgb2xyzD65Mat`. Grey is written as `Y` alone. Channels are written in name order, the order
  of pfstools' `std::map`.

## Refused

- A frame header that breaks the limits above, a tag line without `=`, an empty channel name, a missing `ENDH`, or truncated samples.
- On write: channel names longer than 30 characters. pfstools reads names with a 32-byte `fgets`,
  so 30 is the longest name that survives.

## Unverified

- Streams of more than one frame were checked only against this writer. No pfstools program here
  writes several frames to a file.

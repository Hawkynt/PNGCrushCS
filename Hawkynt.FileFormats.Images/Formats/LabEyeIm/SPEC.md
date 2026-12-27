# LabEye / IFUNC Image Memory (`.im`)

Issue #728. Read and write. The IM format of the LabEye and IFUNC image-processing systems, best known
today as the `IM` format of PIL and Pillow ("IFUNC Image Memory"). One file holds a text header, an
optional colour lookup table and one or more frames of raw samples.

## Provenance

- **Rung 1, converted:** Pillow 13.0.0 (MIT-CMU), `src/PIL/ImImagePlugin.py` (header grammar, the
  `OPEN` and `SAVE` tables, the LUT rules, the frame layout), `src/libImaging/Unpack.c` (what each raw
  mode means), `src/libImaging/BitDecode.c` (`L*n` with odd bit counts), `src/libImaging/Convert.c`
  (`cmyk2rgb`) and `src/libImaging/ConvertYCbCr.c` (`ImagingConvertYCbCr2RGB` and its tables, copied
  exactly). See `THIRD-PARTY-NOTICE.Pillow.txt`.
- No published specification and no second implementation exist; abydos and dexvert route this format
  through Pillow. Pillow is the de facto specification and the oracle.

## Layout

```
Image type: RGB image\r\n          header: "Key: value" lines, CR LF or LF, each at most 100 bytes
Name: hopper.im\r\n
Image size (x*y): 128*128\r\n
File size (no of images): 1\r\n
Lut: 1\r\n                          (only with a lookup table; the value is not looked at)
\0 ... \0                            NUL padding (Pillow pads to offset 511)
\x1A                                 end of header
[768 bytes LUT: 256 red, 256 green, 256 blue]   only when the header has a "Lut" line
frame 0, frame 1, ...                raw samples, bottom row first
```

- A header line is `^([A-Za-z][^:]*):[ \t]*(.*)$`. A line that does not match is an error. A CR is
  ignored before a line. A NUL or `0x1A` ends the header; after a NUL everything up to the next `0x1A`
  is skipped.
- At least one of the nine known keys must be present: `Image type`, `Image size (x*y)`,
  `File size (no of images)`, `Lut`, `Name`, `Comment` (may repeat), `Date`,
  `Digitalization equipment`, `Scale (x,y)`. Other keys are kept as they are.
- Defaults: `Image type` greyscale, size 512 x 512, one frame.
- `Image size` and `Scale` separate numbers with `*` or `,`.

## Image types

Every layout is stored **bottom row first**: Pillow reads and writes all of them with orientation -1.

The value of `Image type` selects the layout. Line-interleaved means one row of the first band, then
the same row of the next band, and so on.

| `Image type` | Pillow mode | Layout of one row |
|---|---|---|
| `0 1 image`, `L 1 image`, `B1 image` | `1` | 1 bit a pixel, MSB first, 1 = white, padded to a byte |
| `Greyscale image`, `Grayscale image` | `L` (`P` with a coloured LUT) | 1 byte a pixel |
| `B2 image`, `B4 image` | `P` | 2 or 4 bits a pixel, MSB first, padded to a byte |
| `RGB image` | `RGB` | line-interleaved R, G, B |
| `X 24 image` | `RGB` | pixel-interleaved R G B |
| `RGB3 image`, `RYB3 image` | `RGB` | not per row: three whole planes, in the order G, R, B (as Pillow reads them) |
| `LA image` | `LA` | line-interleaved L, A |
| `PA image` | `LA` (`PA` with a coloured LUT) | line-interleaved index, A |
| `RGBA image` | `RGBA` | line-interleaved R, G, B, A |
| `RGBX image` | `RGB` | line-interleaved R, G, B, X (X dropped) |
| `CMYK image` | `CMYK` | line-interleaved C, M, Y, K |
| `YCC image` | `YCbCr` | line-interleaved Y, Cb, Cr |
| `L 16 image`, `L 16L image` | `I;16` | 16-bit little-endian |
| `L 16B image` | `I;16B` | 16-bit big-endian |
| `L 32S image` | `I` | 32-bit signed little-endian |
| `L 32 S image` | `I` | 32-bit little-endian, read unsigned and kept as the same 32 bits |
| `L 32 F image` | `F` | 32-bit unsigned little-endian whole number, as a float |
| `L 8 image`, `L 8S image` | `F` | 8-bit unsigned or signed, as a float |
| `L 16S image` | `F` | 16-bit signed little-endian, as a float |
| `L 32 image` | `F` | 32-bit unsigned little-endian, as a float |
| `L 32F image` | `F` | IEEE single little-endian |
| `L*n image`, n = 8, 16, 32 | `F` | n-bit unsigned little-endian, as a float (so `L*16` is not `L 16`) |
| `L*n image`, other n in 2..32 | `F` | n bits a sample, LSB first, each row padded to a byte; the bit buffer is not cleared between rows (Pillow's bit decoder) |
| `L*16L`, `L*16B`, `L*8S`, ... | as the `L` variant with a space | |

`RLB image` and `RYB image` are in Pillow's table with a raw mode no unpacker has; Pillow cannot read
them and neither can this package. Unknown types are refused by name.

## The lookup table

When the header has `Lut`, 768 bytes follow the header: 256 red, then 256 green, then 256 blue.

- `L`, `P`, `LA`, `PA`: if any entry has red, green and blue different, the image becomes `P` (or
  `PA`) with that palette. A grey table is kept but not applied (Pillow stores it and never uses it).
- `RGB`: kept, not applied (the same).
- `P` without a coloured table uses Pillow's default palette, entry *i* = grey *i*.

## Frames

`File size (no of images)` frames follow one another. A frame is `rows x bytes-per-row` long for the
row layouts above, and `3 x width x height` for `RGB3`/`RYB3`.

Pillow's `seek` computes the frame size as `ceil(width x 8 x len(mode) / 8) x height` (one bit for
`1`). That is the true size for `1`, `L`, `P`, `LA`, `RGB`, `RGBA`, `CMYK`, but not for `I;16`, `I`,
`F` or `YCbCr`, where Pillow's later frames start at the wrong offset. This package uses the true size.

## Writing

As Pillow writes: the header lines, NUL padding up to offset 511, `0x1A` at offset 511, then the LUT
for `P`/`PA`, then the samples. Pillow writes `1`, `L`, `LA`, `P`, `PA`, `I`, `I;16`, `I;16L`,
`I;16B`, `F`, `RGB`, `RGBA`, `RGBX`, `CMYK` and `YCbCr`, and so does this package; a file that was read
is written back with its own header lines, LUT and samples.

From a picture: black-and-white `Indexed1` as `0 1`, `Gray8` as greyscale, `Gray16` as `L 16`,
`GrayF32` as `L 32F`, `GrayAlpha16` as `LA`, indexed pictures as `P` with a LUT (with an alpha table as
`PA`), `Rgb24` as `RGB`, everything with alpha as `RGBA`, anything else as `RGB`.

## Mapping to pictures

Each frame is one page of `IMultiImageFileFormat`. `1` and `L` are `Gray8`, `P` is `Indexed8`, `PA` is
`Indexed8` with an alpha table, `LA` is `GrayAlpha16`, `RGB` is `Rgb24`, `RGBA` is `Rgba32`, `CMYK`
and `YCbCr` are converted to `Rgb24` with Pillow's own formulas, `I;16` and `I;16B` are `Gray16`.
`I` and `F` are spread over `Gray16` between the lowest and the highest finite value of the whole file;
`Samples(frame)` gives the values themselves.

## Detection

The first line must be a header line with one of the nine known keys, at most 100 bytes long. The
`.im` extension is shared with Atari Image Manager, a headerless bitmap, which this does not match.

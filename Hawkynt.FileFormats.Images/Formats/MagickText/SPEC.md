# ImageMagick pixel enumeration (`.txt`)

Read and write. A line of text for every pixel, as `magick picture.png txt:` prints it.

```text
# ImageMagick pixel enumeration: 2,1,0,255,srgba
0,0: (160,82,45,255)  #A0522DFF  sienna
1,0: (10,20,30,128)  #0A141E80  srgba(10,20,30,0.501961)
```

## Sources

- **Rung 1:** [ImageMagick](https://github.com/ImageMagick/ImageMagick) 7.1.2-39 (ImageMagick License): `coders/txt.c`, and `color.c`, `colorspace.c`,
  `colorspace-private.h`, `option.c` of `MagickCore` for tuples, names and colour spaces.
- 140 real files of ImageMagick 6 and 7 for the older forms.

## Header

`# ImageMagick pixel enumeration: ` and, separated by commas:

| Field | Meaning |
| --- | --- |
| width, height | pixels |
| meta channels | further samples of a pixel that are no colour; the field is missing in files of ImageMagick 6 and early 7 |
| maximum | the sample of full intensity, 255, 65535 or 4294967295 |
| colour space | name in any case, with an `a` behind it if there is alpha; `lab` is `cielab` |

- The range of the samples is 2ⁿ−1 for the smallest n with 2ⁿ ≥ maximum: a maximum of 100 means samples up to 127.
- **`rgb` in a header of four fields is sRGB.** ImageMagick before 6.7.7 called it so: such files name 0,0,128 `navy` and give 160,82,45 as
  `sienna`. In a header of five fields `rgb` is linear.

## Pixels

`x,y: (samples)`, then what nobody needs to read: the samples in hexadecimal, and a name or the colour as CSS writes it.

- Order of the samples: colours, black of `cmyk`, alpha, meta channels. `gray` and `lineargray` have one colour; files of ImageMagick 6 repeat
  it three times.
- Blanks may fill the samples to one width: `(  0,128,  0)`.
- A sample with `%` is a part of the range. Alpha without `%` beside such samples is a part of 1: `(50%,50%,50%,1)` is opaque.
  So it is in the form with a name, `x,y: srgba(10,20,30,0.5)`.
- Pixels may come in any order; the last of two for one place counts. One outside the picture is left out.
- Pixels may be missing. They are white and opaque; in `cmyk` all four samples are 0.
- Lines end with `0A` or `0D 0A`. Empty lines and other lines with `#` say nothing.

## Several pictures

The next header starts the next picture. Anything else behind the last pixel of a picture ends the file.

## Colours

Pictures are shown in sRGB, converted as ImageMagick does with `-colorspace sRGB`, 8 bits a sample for a range up to 255, else 16.

| Spaces | |
| --- | --- |
| as stored | `srgb`, `transparent`, `undefined`, `gray` |
| sRGB transfer | `rgb`, `scrgb`, `lineargray` |
| subtractive | `cmy`, `cmyk` |
| hue | `hcl`, `hclp`, `hsb`, `hsi`, `hsl`, `hsv`, `hwb` |
| other primaries | `adobe98`, `displayp3`, `prophoto`, all with the transfer of sRGB |
| CIE, D65 | `xyz`, `xyy`, `cielab`, `lch`, `lchab`, `lchuv`, `luv` |
| cones | `lms`, `cat02lms`, `oklab`, `oklch`, `jzazbz` (white of 10000 cd/m²) |
| luma | `ycbcr`, `rec601ycbcr`, `rec709ycbcr`, `ypbpr`, `ydbdr`, `yiq`, `yuv`, `ohta`, `ycc` |
| film | `log`, black at 95, white at 685 of 1024 |

Signed samples have their zero at half the range.

## Reading and writing here

- Refused: a maximum above 32 bits, a pixel with fewer samples than the header asks for, a file that ends within a line, and one that holds
  the first pixels in order and then ends: that is a file cut off. ImageMagick fills such a picture with white and warns.
- A picture may have 8 pixels for every byte of the file, or a million pixels, whichever is more; a meta channel counts as another pixel.
- Percentages and fractions are rounded; ImageMagick cuts them, and reads alpha of 1 beside percentages as nearly transparent.
- ImageMagick loses step with the pixels at an empty line, and does not read a picture behind one with missing pixels.
- Written: the five fields, and ranges of 255, 65535 or 4294967295, as ImageMagick 7 writes them, byte for byte.

## Not read

- A picture in `lab` of an ImageMagick 6 that stored negative a and b from the top of the range; the file does not tell. It is read as
  ImageMagick 7 reads it.
- `sparse-color:` and `text:`, which `txt.c` writes or reads too: a list of arguments, and text to be drawn.

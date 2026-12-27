# HIPS (Human Information Processing Laboratory image sequence)

Issue #723. Read and write. The image-sequence format of HIPS, Michael Landy's image-processing system
from NYU (1982; HIPS-2 1991). A text header is followed by the frames as raw samples. The format has no
extension of its own; this package registers `.hips` (and `.hips1`, `.hips2` as QuIP's tests name them).

## Provenance

- **Rung 1, converted:** Netpbm `converter/pgm/hipstopgm.c`, "Copyright (C) 1989 by Jef Poskanzer",
  permissive notice. It reads the HIPS-1 header and byte frames only. See
  `THIRD-PARTY-NOTICE.hipstopgm.txt`.
- **Rung 2, specification only:** NASA QuIP `libsrc/hips/rdoldhdr.c`, `readhdr.c`, `writehdr.c` and
  `include/hips/hips_pf.h` ("Copyright (c) 1991 Michael Landy", a disclaimer and no grant, inside a
  NOSA 1.3 repository). The HIPS-1 history and description rules, the whole HIPS-2 header, the
  extended parameters and the pixel-format codes were taken from them as a description; no code was
  carried over.
- **Oracle:** `hipstopgm` of Netpbm 10.86.51 for HIPS-1 byte files. No program that reads the other
  pixel formats or HIPS-2 was available; those are checked against hand-laid files only.

## HIPS-1 header

Lines end in LF. Numbers are read as `scanf("%d")` reads them, so they may share a line; HIPS writes
each on its own line, which is the form `hipstopgm` needs.

```
orig_name                    one line
seq_name                     one line
num_frame                    number, rest of the line skipped
orig_date                    one line
rows cols bits_per_pixel bit_packing pixel_format    numbers, rest of the last line skipped
seq_history                  one line; while a line ends in "|\" (bar, backslash, LF) the next belongs to it
seq_desc                     lines up to a line that is exactly "."
```

`bit_packing` 1 with pixel format 0 means bits packed most significant first (pixel format 30), 2
least significant first (31).

## HIPS-2 header

```
HIPS
orig_name
seq_name
num_frame
orig_date
orows ocols rows cols frow fcol pixel_format numcolor   numbers
sizehist                     number, then exactly that many bytes of history
sizedesc                     number, then exactly that many bytes of description
numparam                     number
name type count value        one line each: type c (ASCII), b (byte), s (short), i (int), f (float)
                             count 1: the value itself; count > 1: an offset into the binary area
sizebin                      number (QuIP pads this line with leading blanks so that the header up to
                             here is a multiple of 4 bytes)
binary area                  sizebin bytes; each array parameter padded to a multiple of 4
```

`orows` x `ocols` is the stored image; `rows`, `cols`, `frow`, `fcol` a region of interest in it.
`num_frame` counts every stored frame, colour planes included (`numcolor`).

## Pixel formats

| Code | Name | Bytes | Picture |
|---|---|---|---|
| 0 | byte | 1 | `Gray8` |
| 1 | short | 2 | spread |
| 2 | int | 4 | spread |
| 3 | float | 4 | spread |
| 4 | complex (real, imaginary floats) | 8 | magnitude, spread |
| 6 | double | 8 | spread |
| 7 | double complex | 16 | magnitude, spread |
| 30 | packed bits, MSB first | rows x ceil(cols / 8) | `Gray8`, 1 white |
| 31 | packed bits, LSB first | rows x ceil(cols / 8) | `Gray8`, 1 white |
| 32 | signed byte | 1 | spread |
| 33 | unsigned short | 2 | `Gray16` |
| 34 | unsigned int | 4 | spread |
| 35 | RGB | 3 | `Rgb24` |
| 36 | RGBZ | 4 | `Rgb24` |
| 37 | ZRGB | 4 | `Rgb24` |
| 41 | BGR | 3 | `Rgb24` |
| 42 | BGRZ | 4 | `Rgb24` |
| 43 | ZBGR | 4 | `Rgb24` |

"Spread" means spread over `Gray16` between the lowest and the highest finite value of the whole
file, as the other scientific formats here do. ASCII (5), quad trees (10, 11), histograms (12),
spanning trees (13), 3-D plots (24), mixed frames (40), pyramids (50, 51) and the special formats
from 100 up are refused by name.

**Byte order (hypothesis).** HIPS writes multi-byte samples in the order of the machine that wrote
them and records it nowhere. This package reads little-endian unless the file is float, double or
complex and its values make sense only big-endian. The writer writes little-endian.

## Writing

HIPS-1 for byte, short, int, float and complex (and packed bits through `bit_packing`), which is
also what `hipstopgm` reads; HIPS-2 for every other pixel format, and for files that were read as
HIPS-2. A file that was read is written back with its own header text and parameters.

From a picture: `Gray8` as byte, black-and-white indexed pictures as packed bits (MSB first),
`Gray16` as unsigned short (HIPS-2), floating-point grey as float, colour as RGB (HIPS-2).

## Mapping to pictures

Each frame is one page of `IMultiImageFileFormat`.

## Detection

HIPS-2 opens with the line `HIPS`. HIPS-1 has no signature; a header whose lines three and five to
nine are numbers, followed later by a line `.`, is taken only under the `.hips` names.

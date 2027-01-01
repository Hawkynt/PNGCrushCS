# Scriptable Network Graphics (`.sng`)

Issue #1028. Read and write. A PNG written out as text, one block for each chunk, to be edited by hand or made by a script. The
program `sng` turns it into a PNG and back.

## Sources

- **Rung 1:** the manual (`sng.adoc`) and the compiler and decompiler of `sng` 1.1.2 by Eric S. Raymond, under the licence of
  libpng and zlib. What the chunks mean is in the PNG specification.
- The transformations of pixels are those of `png_write_png` in libpng.

```mermaid
flowchart LR
  T["#SNG: first line"] --> H["IHDR { … }"] --> C["other chunks"] --> I["IMAGE or IDAT"] --> A["more chunks"]
  I --> P[PNG rows] --> R[picture]
  C --> R
```

## Text

The file starts with `#SNG`; the rest of the first line has no meaning. Bytes above 126 are Latin-1.

| Element | Form |
|---|---|
| between tokens | white space, `,` `;` `:`, and comments from `#` to the end of the line |
| whole number | decimal, `0x` hexadecimal, a leading `0` octal; may have a sign |
| string | between `"` or `'`, on one line; several in a row are one string |
| `\n` `\t` `\b` `\r` | the characters these are in C |
| `\x` and up to 2 digits | hexadecimal |
| `\0` and up to 2 digits | octal |
| `\1` to `\9` and up to 2 more digits | decimal, as the program reads it |
| `\^` and one of `@` to `_` | control character, as the program writes it |
| `\` and anything else | that character |
| colour | `(red, green, blue)`, or a string with a name of X11; case and spaces do not matter |

## Data

Ends at `;` or `}`.

| Starts with | Content |
|---|---|
| a string | its bytes |
| `base64` | one byte for each character: `0`–`9`, `A`–`Z`, `a`–`z`, `+`, `/` are 0 to 63. This is not the base64 of RFC 4648 |
| `hex` | two digits for each byte |
| `P1` width height | `0` or `1` for each pixel |
| `P3` width height maximum | decimal numbers, one for each sample, not scaled to the maximum |

`P1` and `P3` have to state the size in `IHDR`.

## Chunks

| Block | Fields |
|---|---|
| `IHDR` | `width` `height` `bitdepth`, `using` `grayscale` `color` `palette` `alpha`, `with interlace` |
| `PLTE` | colours |
| `gAMA` `sRGB` | one number |
| `cHRM` | `white` `red` `green` `blue`, each `(x, y)` |
| `iCCP` | `name`, `profile` data |
| `sBIT` `bKGD` `tRNS` | `red` `green` `blue`, or `gray`; `sBIT` also `alpha`; `bKGD` `index` and `tRNS` only numbers where there is a palette |
| `hIST` | numbers |
| `pHYs` | `xpixels` `ypixels` `per meter` |
| `oFFs` | `xoffset` `yoffset` `unit pixels` or `micrometers` |
| `sCAL` | `unit meter` or `radian`, `width` `height` |
| `pCAL` | `name` `x0` `x1` `mapping linear`, `euler`, `exponential` or `hyperbolic`, `unit`, `parameters` up to the end of the block |
| `sPLT` | `name` `depth`, then a colour, alpha and frequency for each entry |
| `tIME` | `year` `month` `day` `hour` `minute` `second` |
| `tEXt` `zTXt` | `keyword` `text` |
| `iTXt` | `language` `keyword` `translated` `text` `compressed` |
| `gIFg` | `disposal` `input` `delay` in seconds |
| `gIFx` | `identifier` (8 characters) `code` (3) `data` |
| `private` name | data; every other chunk |
| `IDAT` | data: the compressed rows of the PNG, in one or more blocks |
| `IMAGE` | `options` and `pixels` data: the rows, not interlaced |

A block that lacks a field PNG needs is left out, but for `IHDR`, `PLTE` and `IMAGE`. Chunks get the place PNG wants where the text
has them elsewhere.

## Pixels below 8 bits

The manual wants a byte for each pixel, and so the program wrote them up to 1.0.6. Its compiler takes packed rows only, as PNG has
them. Both are read: the number of bytes tells which it is, and in a picture one pixel wide a value too large for the depth does.

Since 1.1.0 the program states a depth of 8 for such a picture and writes the small values, so that grey turns almost black. The
file does not say so, and it is read as it stands.

## Options

Applied in this order, whatever the order in the text. `+` may stand between them.

| Option | The data holds |
|---|---|
| `strip_filler` | an unused sample before each grey or RGB pixel |
| `packswap` | packed pixels, the first in the lowest bits |
| `packing` | a byte for each pixel |
| `swap_endian` | 16-bit samples, the low byte first |
| `shift` | samples of the depth `sBIT` states, to be widened by repeating their bits |
| `swap_alpha` | alpha before the colour |
| `invert_alpha` | 0 for opaque |
| `bgr` | blue first |
| `invert_mono` | grey with 0 for white |

## Writing

- Every chunk of the picture is written. One is `private` if it has no block of its own, or if the compiler refuses what its block
  would hold: a text that is empty or longer than 8187 bytes, an `iTXt` without language or translated keyword, offsets that are not
  above zero, negative numbers in `pCAL`, a `hIST` that does not match the palette.
- The palette PNG lets a picture without indices suggest is left out: the compiler takes `PLTE` only where pixels are indices.
- Pixels are `base64` where all bytes are below 64, otherwise `hex`, one line for each row.
- Pictures with a palette get a depth of 8, so that one character is one pixel in up to 64 colours. Rows of a PNG below 8 bits stay
  packed, which the compiler needs.
- Numbers have no exponent, and a digit before the point: the compiler cannot read `1e-05` or `.5`.

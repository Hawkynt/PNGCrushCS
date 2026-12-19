# Apple CgBI PNG ("iPhone-optimised" PNG)

The PNG variant Xcode's `pngcrush -iphone` produces for iOS app bundles. Same signature and
usually the same `.png` name as ordinary PNG, but not readable by PNG decoders.

## Sources

- **Rung 1** (as a specification and for the exact arithmetic, no code carried over):
  stb_image (MIT / public domain), commit `2186693`, `stbi__de_iphone` and the CgBI branch of
  `stbi__parse_png_file` — the un-premultiply rounding `(c × 255 + a / 2) / a` is taken from it;
  pincrush (MIT, Dustin L. Howett), commit `2f61dfc`, for how files are written: CgBI chunk
  `50 00 20 06` (`…02` when the source had alpha), sRGB intent 0, filter None, premultiply
  `c × a / 255` with blue and red swapped, raw deflate. See `THIRD-PARTY-NOTICE.Cgbi.txt`.
- Oracle: stb_image built locally with `stbi_convert_iphone_png_to_rgb(1)` and
  `stbi_set_unpremultiply_on_load(1)`, decoding to RGBA (a 15-line harness).

## Layout

- PNG signature, then a `CgBI` chunk with 4 bytes whose meaning Apple never published (seen:
  `50 00 20 06`, `50 00 20 02`, `30 00 20 02`); they are kept as read.
- The usual PNG chunks. `IHDR` is 8-bit truecolour (2) or truecolour with alpha (6).
- `IDAT` data is a raw deflate stream (no zlib header, no Adler-32); the filtered scanlines,
  filters and Adam7 interlacing are those of PNG.
- Samples are B, G, R (and A); with alpha the colours are premultiplied.
- `iDOT` (Apple's index of IDAT offsets for parallel decoding) is dropped when read: it would be
  stale after rewriting.

## Detection

A PNG signature followed by `CgBI` at offset 12, checked before PNG (priority 50). Ordinary PNG
files never match, and the PNG reader itself is not changed: a CgBI file is decoded by inflating
its raw deflate data, wrapping it as an ordinary zlib-stored PNG stream and handing that to the
existing PNG unfilter/de-interlace code. Normal PNG behaviour and speed are therefore untouched;
PNG files are still found by `.png`, CgBI files by content whatever they are called. The
registered extension is `.cgbi.png` only, so `.png` keeps meaning PNG.

## Refusals

Missing `CgBI` at offset 12; a critical chunk failing its CRC; a repeated `CgBI` or `IHDR`;
colour types other than 2 and 6 or depths other than 8 (no such file has been seen); unknown
critical chunks (`PLTE` included); no `IDAT`; a picture the IDAT data cannot possibly hold (more
than 1032 × the compressed size, checked before allocating); deflate data that does not inflate
to exactly the filtered size.

## Mapping

Read as `Rgb24` or `Rgba32`, alpha un-premultiplied exactly as stb_image does (alpha 0 keeps the
stored colour). Written always as premultiplied BGRA (pincrush's choice), non-interlaced,
filter None, with `sRGB` added when neither `sRGB` nor `iCCP` is present. Premultiplication
loses colour precision in translucent pixels and all colour in transparent ones.

## Verified

- Three hand-assembled files (premultiplied BGRA with every filter type, split IDAT; the same
  Adam7-interlaced; BGR) decode to stb_image's RGBA (SHA-256 committed).
- The 12 dexvert `iOSOptimizedPNG` samples and cgbi-to-png's test image decode to stb_image's
  RGBA (test with `CGBI_CORPUS`).
- stb_image reads what this writer writes to the same pixels (test with `STB_CGBI`).

## Not verified

- Apple's own decoder (only available on macOS/iOS) and Xcode's `pngcrush -revert-iphone-optimizations`.
- CgBI files with palettes or greyscale: Apple's tool converts those to truecolour, and none was found.
- pincrush itself could not be used as a second oracle: with this machine's libpng 1.6 it fails
  ("info change after png_start_read_image").

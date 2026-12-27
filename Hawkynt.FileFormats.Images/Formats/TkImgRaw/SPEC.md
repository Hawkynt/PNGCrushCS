# TkImg RAW (`.raw`)

The raw format of TkImg's `img::raw` photo handler for Tcl/Tk: seven text lines and then the samples, as they lie
in memory. Issue #739.

## Sources

* Rung 1: TkImg `raw/raw.c` (`readHeaderLine`, `readHeader`, `writeHeader`, `CommonRead`), Copyright 2001-2025 Paul
  Obermeier, under TkImg's BSD-style licence (`license.terms`); notice in `THIRD-PARTY-NOTICE.TkImg.txt`.
* Man page `img-raw(3tk)`.
* TkImg's own test images `tests/rawimgs/*.raw` (every type, 1 to 4 channels, both scan orders), committed as
  fixtures under the same licence.

## Header

Seven lines in this order, each ended by `\n`. A line holds at most 19 characters before its `\n`; TkImg refuses a
longer one. Writers pad each line with spaces to 19 characters, so the header is 140 bytes, but a reader takes the
samples from right after the seventh `\n`.

| Line | Field | Values |
|------|-------|--------|
| 1 | `Magic=` | `RAW` |
| 2 | `Width=` | 1 or more |
| 3 | `Height=` | 1 or more |
| 4 | `NumChan=` | 1 grey, 2 grey and alpha, 3 RGB, 4 RGBA |
| 5 | `ByteOrder=` | `Intel` (little-endian) or `Motorola` (big-endian) |
| 6 | `ScanOrder=` | `TopDown` or `BottomUp` (first row in the file is the bottom one) |
| 7 | `PixelType=` | `double`, `float`, `int`, `short`, `byte` |

Each field is read the way `sscanf` reads `Name=%d` or `Name=%s`: the name must match exactly, blanks after `=` are
skipped, a number ends at the first character that is not a digit, a word at the first blank. Names and words are
case-sensitive.

## Samples

`Width * Height * NumChan` samples, the channels of a pixel together, a row after the other. `int` is an unsigned
32-bit number, `short` an unsigned 16-bit one, `byte` unsigned 8 bits; `float` and `double` are IEEE 754. There is no
row padding and nothing after the samples is read.

## Picture

* `byte` is shown as it is.
* `short` is shown as it is, at 16 bits.
* `int`, `float` and `double` are spread over 16 bits between the lowest and the highest value of each channel, the
  way TkImg's default `-map minmax` spreads them over 8 bits. A channel with a single value is black.
* The numbers themselves stay in `Samples`; `Sample(x, y, channel)` reads one, rows counted from the top.

## Writer

Writes the seven lines padded as TkImg does, then the samples in the stated byte and scan order. A file that was read
is written back byte for byte (bar header padding, which is normalised). From a picture: 8-bit pictures become
`byte`, 16-bit ones `short`, floating-point ones `float`; grey, grey and alpha, RGB and RGBA keep their channels.

TkImg's own writer only writes `byte` in the machine's byte order, and it writes the rows top-down even when told
`-scanorder BottomUp`, so its `BottomUp` files show upside down when read back; that is not copied.

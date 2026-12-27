# Gould scanner / imaging system file

Issue #721. Read and write. Files of the Gould imaging systems and scanners, as Netpbm's `gouldtoppm`
reads them. The format has no extension of its own; this package registers `.gould`.

## Provenance

- **Rung 1, converted:** Netpbm `converter/ppm/gouldtoppm.c`, "Copyright (C) 1990 Stephen P.
  Lesniewski", permission to use, copy, modify and distribute with the notice kept. See
  `THIRD-PARTY-NOTICE.gouldtoppm.txt`. It is the only description of the format there is.
- **Oracle:** `gouldtoppm` of Netpbm 10.86.51. No Gould file was found anywhere and no program writes
  one, so the fixtures are laid out by hand from the reader.

## Layout

All numbers little-endian.

| Offset | Size | Field |
|---|---|---|
| 0 | 2 | not read |
| 2 | 2 | line count ("old") |
| 4 | 2 | bytes a line ("old") |
| 6 | 2 | bits a pixel: 1, 2, 4 or 8 |
| 8 | 2 | header records of 512 bytes, the first included |
| 10 | 2 | not read |
| 12 | 4 | line count ("new"), used where the old one is 0 |
| 16 | 4 | bytes a line ("new"), used where the old one is 0 |
| 20 | 4 | `NB`, consulted only for 0 bits a pixel, which is refused first |
| 24 | 488 | not read |

Further header records follow when the record count is above 1; they are skipped. Then come the
lines, top first, `bytes a line` each. Columns are `bytes a line x 8 / bits a pixel`.

## What can be read

`gouldtoppm` accepts 1, 2, 4 and 8 bits a pixel and then takes `bits / 8` as the colour type. Only 8
bits gives a colour type it can draw (1: one grey byte a pixel); 1, 2 and 4 give 0, which it
refuses. Its branches for two and three bytes a pixel cannot be reached, because 16 and 24 bits are
refused before. So **8-bit grey is all the format is known to hold**, and that is what is read and
written. The issue's "RGB planes" have no support in the only source; 1, 2, 4, 16 and 24 bits are
refused by name.

`gouldtoppm` does not notice a file that ends early; this package refuses one.

## Writing

One 512-byte record: line count and bytes a line in the old fields where they fit in 16 bits
(otherwise 0 there) and always in the new fields, 8 bits a pixel, one record. A file that was read
is written back with its own header records.

## Mapping to pictures

`Gray8`, one image. Anything else is turned grey on the way in.

## Detection

There is no signature; the extension decides.

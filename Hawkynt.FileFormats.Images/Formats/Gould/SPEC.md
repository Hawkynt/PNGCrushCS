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
| 20 | 4 | `NB`, bytes a pixel, used where bits a pixel is 0; `gouldtoppm` refuses 0 before it gets there |
| 24 | 488 | not read |

Further header records follow when the record count is above 1; they are skipped. Then come the
lines, top first, `bytes a line` each. Columns are `bytes a line x 8 / bits a pixel`.

## What can be read

`gouldtoppm` draws by bytes a pixel, which it takes as `bits / 8`, or as `NB` where bits a pixel is 0:

| Bytes a pixel | Layout | Reached |
|---|---|---|
| 0 | none, refused | from 1, 2 and 4 bits |
| 1 | one grey byte | from 8 bits |
| 2 | interleaved: the first byte is red, the second green and blue | never |
| 3 and more | interleaved: red, green, blue, three bytes read a pixel | never |

The last two cases cannot be reached: the header check before them refuses every depth except 1, 2, 4
and 8, 0 included, so neither 16 or 24 bits nor `NB` ever selects them. The **RGB** layout the issue
asks for is therefore known from the code, but no oracle can confirm it and no RGB file was found. It
is also interleaved, not in planes.

This package reads and writes **8-bit grey**, the only depth `gouldtoppm` draws, and refuses every
other depth by name. RGB is open.

`gouldtoppm` does not notice a file that ends early; this package refuses one.

## Writing

One 512-byte record: line count and bytes a line in the old fields where they fit in 16 bits
(otherwise 0 there) and always in the new fields, 8 bits a pixel, one record. A file that was read
is written back with its own header records.

## Mapping to pictures

`Gray8`, one image. Anything else is turned grey on the way in.

## Detection

There is no signature; the extension decides, where the header is valid and the file holds what it
states. It is asked before any signature, because a small picture's header reads like another
format's: 1 line of 1 byte opens like an icon.

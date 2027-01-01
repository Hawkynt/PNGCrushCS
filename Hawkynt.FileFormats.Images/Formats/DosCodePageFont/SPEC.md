# DOS code page font (`.cpi`, `.cpx`, `.cp`)

Issue #1003. Read and write. The screen fonts of MS-DOS, PC DOS, DR DOS, FreeDOS, Windows NT and the Linux console: 256 characters in
several heights for each code page.

## Sources

- **Rung 1:** `modules/misc-font.c` of Deark and `microsoft/cpi.py` of monobit (both MIT); the NRV2B decoder of CompressionWorkbench
  (LGPL-3.0-or-later).
- John Elliott, [CPI file format](https://www.seasip.info/DOS/CPI/cpi.html).

## File

```mermaid
flowchart LR
  H["head, 23"] --> X["DRFONT only: sizes"] --> N["number of entries, 2"] --> E["entry: code page and device"] --> B["body: fonts"]
  E -- next --> E2["entry"] --> B2["body"]
  B2 --> T["copyright text"]
```

Numbers are stored least significant byte first.

| Head | Size |
|---|---|
| FF `FONT   `, FF `FONT.NT` or 7F `DRFONT ` | 8 |
| zero | 8 |
| number of pointers, 1 | 2 |
| type of the pointer, 1 | 1 |
| place of the number of entries | 4 |

In `DRFONT` the number of sizes n follows (1), the bytes a glyph takes in each size (n × 1) and where the glyphs of each size start
(n × 4).

| Entry | Size |
|---|---|
| size of this entry: 28, in some files 26 | 2 |
| place of the next entry | 4 |
| device: 1 screen, 2 printer | 2 |
| name of the device, filled up with blanks: `EGA`, `LCD`, `4201` | 8 |
| code page | 2 |
| zero | 6 |
| place of the body (2 bytes in an entry of 26) | 4 |

Places count from the start of the file, in `FONT.NT` from the start of the entry. The last entry has 0, FFFFFFFF or the end of its body
as its next place. Some `FONT` files store places as segment (upper two bytes) and offset: 0009:0026 is B6.

| Body | Size |
|---|---|
| form: 1 `FONT` and `FONT.NT`, 2 `DRFONT`; 0 stands for 1 | 2 |
| number of fonts | 2 |
| size of what follows, in `DRFONT` without the table | 2 |
| for each font: height, width, two aspect ratios (always 0), number of characters | 1, 1, 1, 1, 2 |
| form 1: the glyphs, behind the head of each font | characters × height × bytes of a row |
| form 2: table behind the heads of all fonts, the number of the glyph for each character | 256 × 2 |

A row starts on a fresh byte with the leftmost pixel in the top bit. In `DRFONT` glyph g of size s is at the start of s plus g times the
bytes of a glyph; all code pages share the glyphs.

In the entry of a printer the body holds a kind (2), the length of the escape sequences (2), these and the data of the printer. Early files
of DR DOS call such entries screens; the device 1050, 4201, 4208 or 5202 and a 1 or 2 where the first font would be tell them.

## Single code page (`.cp`)

The Linux console takes one entry of 28 bytes with its body right behind it, without a head, often packed with gzip. The size and the
places in the entry are left over from the file it was cut out of and mean nothing.

## Packed file (`.cpx`)

FreeDOS packs its files as DOS programs with UPX. Within the first 64 bytes:

| Head | Size |
|---|---|
| `UPX!` | 4 |
| version, kind of program (1), method (4: NRV2B with words of 16 bits), level | 1, 1, 1, 1 |
| Adler-32 of the unpacked and of the packed bytes | 4, 4 |
| number of unpacked and of packed bytes | 2, 2 |
| filter: 0 or 6 | 1 |
| sum of the 17 bytes from the version on, modulo 251 | 1 |

The packed bytes follow. Bits come from words of 16 bits, top bit first; a word is taken from the stream when a bit of it is needed.

- 1: a byte of the stream.
- 0: a copy. Number n: start with 1, append a bit, stop if the next bit is 1. For n = 2 the last distance is taken again, else it is
  (n - 3) × 256 + a byte of the stream + 1. The first distance is 1.
- Length: two bits; for 0 a number as above plus 2. One more is copied, and another one for distances beyond D00.

Filter 6: behind each byte E8 or E9 stand two bytes, upper one first, that hold the value plus the position of the E8 or E9 plus 101;
the value is stored lower byte first. The search goes on behind them. The checksum is that of the bytes before this step.

## Reading here

- Each font of each code page is a picture, in the order of the file: 16 characters to a row, white on black.
- A place that leads to no entry or body is tried as segment and offset.
- A file that ends its entries earlier than it says, by a place of 0 or FFFFFFFF or with text at the next place, holds those read so far.
- Entries of printers, text in front of the entries and behind the last one are kept.
- Refused: a file with printers only, anything cut off, entries that lead back, fonts that take more bytes than there are, other UPX
  methods and filters, a wrong checksum.

## Writing here

- Any of the four forms, 28 bytes for each entry, packed with gzip if it was read so. What was read from a `.cpx` is written as `FONT`.
- The last entry points to the text behind it, or is 0 without one; in `FONT.NT` always to the end of its body.
- `DRFONT` needs the same sizes in each code page, at most 8 pixels wide. Glyphs are numbered as they are first used.
- A picture 128 pixels wide and a multiple of 16 up to 4080 high is cut into 256 characters. Any other is scaled to characters of 8x16.
  The font is one for code page 437 of the device EGA.

## Checked

| What | Against | Result |
|---|---|---|
| 43 files, 574 fonts: MS-DOS 5 to 7, PC DOS 4 and 6.3, Windows NT, DR DOS and GEM, FreeDOS, 9 of the Linux console, 4 of monobit | monobit | same code pages, sizes and pixels |
| the 18 packed files of FreeDOS 3.0a | their own checksums; what each leaves in memory when it is run | the same |
| 13 of the files that are not packed, written again | the files | byte for byte |
| `EGA.CPI` of DR DOS, `EGA850.CPI` of PC DOS 4, the files of the Linux console, written again | the files | same fonts; glyphs in another order, the right number of entries, places that count from the start |
| 6 files written in all four forms, 450 fonts | monobit | same |
| files written in three forms | Deark | same glyphs |

Not checked for want of a file: places as segment and offset, entries of 26 bytes, entries of printers. They follow the description and
Deark.

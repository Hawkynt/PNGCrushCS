# NFO (`.nfo`, `.diz`)

Read and write. Lines of text in code page 437 that come with a program or an art pack: `.nfo` about it, `FILE_ID.DIZ` for the list
of files of a mailbox. No header; SAUCE may follow, see [Binary Text](../BinaryText/SPEC.md#sauce).

## Sources

- **Rung 1:** [libansilove](https://github.com/ansilove/libansilove) 1.4.7 (BSD-2-Clause) `loaders/ansi.c`, which reads both as ANSI art:
  control characters and codes.
- **Rung 3:** SAUCE 00.5 for width, font and cells of 9 dots.
- Lines, where libansilove differs: 186 real files.

## Two kinds

- With a code (`1B 5B`) before the first `1A` the text is ANSI art, see [there](../AnsiArt/SPEC.md); 52 of 186 real files are.
- Without one it is plain: every letter has colour 7 on ground 0. The rest of this document is about these.

## Plain text

- `0A` with any number of `0D` before it, or a `0D` alone, ends a line. `09` next column that is a multiple of 8, `1A` end of the text.
  All others are characters, `00` a blank one.
- Blanks and tabs at the end of a line say nothing: they make no line longer.
- Width: TInfo1 of SAUCE if its data type is 1 and it is not 0; else the longest line, at least 80 and at most 4096.
- A longer line goes on in the next row. A line that is just full does not have an empty one behind it.
- Font and cells of 9 dots: as for ANSI art.

## Reading and writing here

- libansilove takes a full line with a line break for two rows, and blanks beyond the last column for a row of their own. Box drawings of
  80 columns fall apart that way, so it is not followed there. It leaves out empty lines at the end, and cuts a `.diz` to its widest line;
  here both stay, and the width is 80.
- Written lines end with `0D 0A` and have no blanks before it. SAUCE is written where the file had it, or where a reader would find
  another width without it.
- A picture is stored as plain text, in the one colour there is, and has SAUCE if it carries texts or the font is not that of 8×16.
- A screen with other colours, or with `1B 5B` as characters, is written with codes, as ANSI art.
- `09`, `0A`, `0D`, `1A` cannot be written as characters. For a picture `1B` is not used either, and the 28 characters that other
  VGA fonts show differently only where they fit exactly.

## Not read

- UTF-8 and other code pages: no sample, and nothing in a file says so.

# FIGlet and TOIlet fonts (`.flf`, `.tlf`)

Issue #1006. Read and write. Letters for headlines, made of characters. FIGlet has fonts of plain text, TOIlet also of all of
Unicode and in colour.

## Sources

- **Rung 1:** [FIGlet](http://www.figlet.org/) 2.2.5 (BSD-3-Clause) and
  [libcaca](https://github.com/cacalabs/libcaca) (WTFPL-2), which TOIlet reads its fonts with.
- **Rung 3:** John Cowan and Paul Burton, *The FIGfont Version 2 FIGfont and FIGdriver Standard* (`figfont.txt` of FIGlet).
- The characters are drawn with [unscii-16](http://viznut.fi/unscii/) 2.1 (public domain).

## Layout

Text. A line ends with `0D 0A`, `0D` or `0A`.

```mermaid
flowchart LR
  H[first line] --> C[comment lines] --> A["95 letters, blank to ~"] --> G["Ä Ö Ü ä ö ü ß"] --> T["tag, letter"] --> T
```

First line: `flf2a` or `tlf2a`, the hard blank, then numbers with blanks between them:

| Number | Meaning |
|---|---|
| height | lines of every letter |
| baseline | lines above the base line |
| max length | the longest line of a letter |
| old layout | how letters are pushed together: -1 not at all, 0 until they touch, 1 to 63 until they overlap by rules |
| comment lines | |
| print direction | 1 from right to left; may be missing, as all that follow |
| full layout | as old layout, with more rules and those for lines below each other |
| tag count | letters with a tag |

What follows the numbers has no meaning.

- The hard blank is drawn as a blank, but is one no other letter is pushed into.
- Blanks at the end of a line of a letter do not count. What is then the last character is the sign for the end and goes, as often as
  it stands there. Mostly it is `@`, two of them in the last line.
- A tag is a number, decimal, octal behind `0` or hexadecimal behind `0x`, and mostly a name. It is the character in Unicode; negative
  numbers are free to use, 0 is the letter for characters the font lacks. Of two letters with one number the last counts.
- Lines of a letter may differ in length.
- Fonts may be packed with ZIP, as the first file of an archive, or with gzip.
- TOIlet: escape sequences `ESC [ n ; n m` set colours: 0 none, 1 and 22 bright letters, 7 and 27 letter and ground swapped,
  8 and 28 hidden, 30 to 37 and 90 to 97 letter, 40 to 47 and 100 to 107 ground, 39 and 49 none.

## Characters

Text is UTF-8. Files that are not have a byte a character, and nothing states which: ISO 8859-1, where the character numbers come
from. If blocks and shades of code page 437 (`B0` to `B2`, `DB` to `DF`) are the most frequent characters beyond ASCII and there are more
than 102 of one, it is that code page. This rule is a hypothesis; one real file (`dosrebel.flf`) needs it.

## Reading here

- The first frame is a sheet of the 95 letters of ASCII and the seven German ones, 16 to a row, up to the last that draws something.
  Each further frame has up to 256 of the letters with a tag. A cell is as large as the widest letter of the frame.
- A character has 8×16 pixels, those of East Asia twice the width. Characters unscii-16 lacks are drawn as the plain one Unicode
  derives them from (Ⓐ as A), the others as an empty box.
- No colour is light grey on black. Blinking and lines through or under letters are not drawn.
- Fonts that end behind `~` are read, as FIGlet does.
- Refused: a font that ends within a letter, a line that is no tag where one has to be, sequences other than for the 16 colours, sheets of
  more than 2 million characters.

## Writing here

- A font that was read is written as it was, except that blank lines between letters go and all lines end as the first does. A packed one is
  written unpacked.
- A picture becomes the letters of ASCII and the German ones: 16 letters wide and 1 to 6 rows of letters high, 7 if nothing stands behind ß, or
  a single row of fewer. A letter has at most 80×50 characters.
- Every cell gets the character of unscii-16 that is exactly it, else the nearest of ASCII and code page 437 and the blocks.
- Without colour, that is light grey on black, it is a font for both programs, with others one for TOIlet.

## Checked

455 different fonts, those of FIGlet, TOIlet and two collections:

- 131720 of 131724 letters are, character for character, what FIGlet 2.2.5 prints. Three of the others are the last of files whose last
  line has no end, which FIGlet drops and TOIlet prints. One stands behind a blank line, where FIGlet stops. Pyramid.flf, whose hard blank
  is beyond ASCII, was not compared.
- FIGlet and TOIlet take rows that are not UTF-8 for empty or for ISO 8859-1; such files were compared after conversion to UTF-8.
- TOIlet cuts letters at the width the first line states or at their first row, drops the sign for the end anywhere in a line, reads
  octal tags as decimal and loses count behind a negative one. It prints 129111 of
  130787 letters as they are here, of the rest FIGlet all but one.
- 417 are written again without a changed byte, 15 were packed, 23 differ in blank lines and line ends only.
- 453 sheets come back from their own picture without a changed pixel; the others are of characters two cells wide and of control characters. Both
  programs print all 45955 letters of these written fonts as they are here.

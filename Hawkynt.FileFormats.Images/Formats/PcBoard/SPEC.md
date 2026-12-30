# PCBoard display file (`.pcb`)

Issue #1022. Read and write. Text in code page 437 for a screen of 80 columns; codes that begin with `@` set the colours and
do other things. No header; SAUCE may follow, see [Binary Text](../BinaryText/SPEC.md#sauce).

## Sources

- **Rung 1:** [libansilove](https://github.com/ansilove/libansilove) 1.4.7 (BSD-2-Clause) `loaders/pcboard.c`: control characters,
  wrapping, `@X` and `@CLS@`.
- **Rung 3:** PCBoard 15.0 manual (Clark Development, 1993), `CUSTBBS.DOC`, "PCBoard @ Macros" and "@X Color Codes": everything
  else. In [pcb15d_3.zip](http://www.bbsdocumentary.com/software/IBM/DOS/PCBOARD/pcb15d_3.zip).

## Codes

| Code | Effect |
|---|---|
| `@Xgl` | two hexadecimal digits, ground and letter, in the order of the EGA's colours; ground 8 to F: 0 to 7, blinking |
| `@CLS@` | clears the screen, cursor to the upper left; the colours stay |
| `@CLREOL@` | clears from the cursor to the end of the line in the ground colour |
| `@POS:n@` | blanks up to position n of the line, the first is 1; nothing if the cursor is there or beyond |
| `@AUTOMORE@` `@BEEP@` `@DELAY:n@` `@HANGUP@` `@MORE@` `@PAUSE@` `@POFF@` `@PON@` `@QOFF@` `@QON@` `@WAIT@` | nothing that stays on the screen |
| `@USER@`, `@CITY:20R@` and the like | something about the caller or the board, which a file does not have: the code is drawn as it stands |

An `@` that begins none of these is a character: in real files the columns behind e-mail addresses only stand below each other
that way.

## Text

- `0D` nothing, `0A` start of the next line, `09` next column that is a multiple of 8, `1A` end. All others are characters.
- After the last column the text goes on in the next line at once, so a full line with a line break is followed by an empty one.
- At the start: letter 7 on ground 0. Cells nothing was written to are black.
- Width: TInfo1 of SAUCE if its data type is 1 and it is not 0, else 80. Height: down to the last line with a character.
- Font, cells of 9 dots and bright grounds: SAUCE says it as for Binary Text, else `IBM VGA`, 8 dots, blinking letters drawn lit.
  The shapes of `IBM VGA` are those of the VGA for the width of the cell, 8 or 9 dots.

## Reading and writing here

- Nothing marks the format, so the file must not have `1B 5B`, which is ANSI, and has to begin with an `@X` code, after line breaks
  and `@CLS@` at most, or have one somewhere and at most one control character in 16.
- libansilove takes grounds 8 to F for bright ones, leaves out the `@` of every code it does not know, and refuses small
  hexadecimal digits, which are read here.
- 28 characters have other shapes in the font libansilove has, which is that of another VGA. A picture gets them only where they
  fit exactly.
- Written files have SAUCE, file type 4, with the width. Lines end after the last cell that is not black.
- `09`, `0A`, `0D`, `1A` cannot be written as characters. For a picture `1B` is not used either, and `@` only where it fits exactly.

## Not verified

- `@@`, which is drawn as two characters; the manual does not say.
- Whether `@CLS@` fills the screen with the ground colour. libansilove leaves it black.

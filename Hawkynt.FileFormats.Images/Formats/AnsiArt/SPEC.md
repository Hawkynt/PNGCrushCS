# ANSI art (`.ans`, `.ansi`)

Read and write. Text in code page 437 for a screen that grows downwards; codes that begin with `1B 5B` set the colours and move
the cursor. No header; SAUCE may follow, see [Binary Text](../BinaryText/SPEC.md#sauce).

## Sources

- **Rung 1:** [libansilove](https://github.com/ansilove/libansilove) 1.4.7 (BSD-2-Clause) `loaders/ansi.c`: control characters,
  wrapping, clearing, inverse, the 24-bit colours of PabloDraw.
- **Rung 1:** FFmpeg (LGPL-2.1-or-later) `libavcodec/ansi.c`: the screen an animation is played on, music, the 256 colours.
- **Rung 3:** ECMA-48 (5th edition) 5.4 for the bytes of a code; SAUCE 00.5 for width, font, bright grounds and cells of 9 dots, and for animations.

## Codes

`1B 5B`, then bytes `30` to `3F` (numbers in decimal, `;` between them), bytes `20` to `2F`, and one byte `40` to `7E` that says what
to do. A number that is missing or 0 counts as 1 when the cursor moves.

| Code | Effect |
|---|---|
| `nA` `nB` `nC` `nD` | cursor n up, down, right, left; it stops at the first row, the first and the last column |
| `r;cH` `r;cf` | cursor to row r, column c, counted from 1 |
| `s` `u` | keeps the cursor, puts it back |
| `2J` | clears the screen, cursor to the upper left; the colours stay |
| `K` `0K` | clears from the cursor to the end of the line in the ground colour |
| `m` | colours, see below |
| `0;r;g;bt` `1;r;g;bt` | ground or letter in 24 bits, until the next code that sets that one |
| others | nothing |

| Number of `m` | Effect |
|---|---|
| none, 0 | letter 7 on ground 0, nothing else |
| 1 / 2, 22 | bright letter on / off |
| 5 / 25 | blinking on / off; a bright ground where SAUCE says so |
| 7 / 27 | letter and ground swapped / not; bright and blinking stay where they are |
| 30 to 37, 40 to 47 | letter, ground: black, red, green, brown, blue, magenta, cyan, light grey |
| 39, 49 | letter 7, ground 0 |
| 38;5;n 48;5;n | letter, ground in one of 256 colours, kept as 24 bits |

The 256 colours: 0 to 7 as 30 to 37, 8 to 15 the same bright, then `16 + 36 r + 6 g + b` with r, g, b from 0 to 5 for the values
0, 95, 135, 175, 215, 255, then 24 greys `8 + 10 (n - 232)`.

## Text

- `0D` first column, `0A` start of the next line, `09` next column that is a multiple of 8, `1A` end. All others are characters, `1B`
  without `5B` behind it too.
- After the last column the text goes on in the next line at once, so a full line with a line break is followed by an empty one.
- Width: TInfo1 of SAUCE if its data type is 1 and it is not 0, else 80. Height: down to the last line with a character.
- Font, cells of 9 dots and bright grounds: SAUCE says it as for Binary Text, else `IBM VGA`, 8 dots, blinking letters drawn lit. A
  font that is not here, those of the Amiga above all, is replaced by `IBM VGA`.

## Animations (ANSImation)

Text that draws over itself. Nothing in it says where a picture ends or how long it is seen: that was the speed of the line.

```mermaid
flowchart TD
  A[SAUCE data type 1?] -- yes, file type 2 --> P[animation]
  A -- yes, another file type --> S[still picture]
  A -- no --> B[play on 80 × 25]
  B -- "one picture, or a move to a row that is not there" --> S
  B -- "2J cleared characters, or those of 2 rows were replaced" --> P
  B -- neither --> S
```

- The screen has TInfo1 columns (0: 80) and TInfo2 rows (0: 25), at most 16384 cells; a larger one is a still picture. It does not
  grow: moves stop at its last row, and the line after that moves everything up, also when a character fills the last place.
- A picture ends before `2J`; before `1;1H` once as many characters are drawn as a row has; when as many are drawn as the screen has
  cells; and with the text. One that is black or looks like the one before is left out.
- Besides the codes above:

| Bytes | Effect |
|---|---|
| `00` `07` | nothing |
| `08` / `0C` | one column back / as `2J` |
| `09` | blanks up to the next column that is a multiple of 8 |
| `0J` `1J` | clears from the cursor to the end, from the start to the cursor and its cell, in the ground colour |
| `1K` `2K` | clears the line up to the cursor and its cell, the whole line |
| `?7l` `?7h` | the cursor stays in the last column, goes on in the next line again |
| `1B 5B 4D` … `0E` | music, passed over if no `1B` comes before the `0E` |

Written: every picture whole, from `1;1H`. A blank in the last place is written as `K`, another character between `?7l` and `?7h`.
SAUCE has file type 2 and the size of the screen. `00`, `07`, `08`, `0C` cannot be characters there. A still picture that would be
taken for an animation gets a record with file type 1.

FFmpeg draws the same screen after any number of bytes, except that it clears in black where the ground has a colour, leaves the cell
of the cursor with `1J` and `1K` (ECMA-48: included), goes back by a dot with `08`, clears the screen with `?7l`, moves the brightness
of a swapped cell to the ground, and begins the values of the 256 colours with 55 instead of 0. It makes a picture of every 6000 bytes.

## Reading and writing here

- libansilove goes on in the next line when `C` would pass the last column, takes 24-bit black for no colour, drops a `1B` that begins
  no code, moves the brightness of a swapped ground to the letter, and passes over `K`, `0D`, 2, 22, 25, 39 and 49. With `-S` it
  stretches files whose SAUCE says that the dots were higher than wide; here the dots stay square.
- A written line ends after the last cell that is not black, and has no line break where it is full.
- Written files have SAUCE where the width is not 80, a ground is bright, or the file had it. Those made from a picture always do.
- `09`, `0A`, `0D`, `1A` cannot be written as characters. For a picture `1B` is not used either, and the 28 characters that other
  VGA fonts show differently only where they fit exactly.
- A bright ground is written as blinking, so a file cannot have both.

## Not read

- The 24-bit colours `38;2;r;g;b` and `48;2;r;g;b`: no sample; their numbers are passed over.
- `?33h` (bright grounds): no sample. In a still picture `?7l`, `0J`, `1J`, `1K`, `2K` and music do nothing.
- The codes of the VT100 that are not above: scrolling regions, inserted and deleted lines, line drawing letters.

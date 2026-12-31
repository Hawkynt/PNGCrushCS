# ANSI art (`.ans`, `.ansi`)

Read and write. Text in code page 437 for a screen that grows downwards; codes that begin with `1B 5B` set the colours and move
the cursor. No header; SAUCE may follow, see [Binary Text](../BinaryText/SPEC.md#sauce).

## Sources

- **Rung 1:** [libansilove](https://github.com/ansilove/libansilove) 1.4.7 (BSD-2-Clause) `loaders/ansi.c`: control characters,
  wrapping, clearing, inverse, the 24-bit colours of PabloDraw.
- **Rung 3:** ECMA-48 (5th edition) 5.4 for the bytes of a code; SAUCE 00.5 for width, font, bright grounds and cells of 9 dots.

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

## Text

- `0D` first column, `0A` start of the next line, `09` next column that is a multiple of 8, `1A` end. All others are characters, `1B`
  without `5B` behind it too.
- After the last column the text goes on in the next line at once, so a full line with a line break is followed by an empty one.
- Width: TInfo1 of SAUCE if its data type is 1 and it is not 0, else 80. Height: down to the last line with a character.
- Font, cells of 9 dots and bright grounds: SAUCE says it as for Binary Text, else `IBM VGA`, 8 dots, blinking letters drawn lit. A
  font that is not here, those of the Amiga above all, is replaced by `IBM VGA`.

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

- The 256 colours and the 24-bit colours of `38` and `48`: no sample.
- `?7l` (no wrapping) and `?33h` (bright grounds): no sample. `0J`, `1J`, `1K`, `2K` do nothing.
- Movement over time (ANSImation, #989): the last state is the picture.

# TUNDRA Draw (`.tnd`)

Issue #1035. Read and write. A text screen in code page 437 whose cells have two colours of 24 bits each. SAUCE may follow, see
[Binary Text](../BinaryText/SPEC.md#sauce).

## Sources

- **Rung 1:** [libansilove](https://github.com/ansilove/libansilove) 1.4.7 (BSD-2-Clause) `loaders/tundra.c`;
  [PabloDraw](https://github.com/cwensley/pablodraw) (MIT) `Character/Types/Tundra.cs`.

## Layout

`18`, `TUNDRA24`, then until the end, numbers with the highest byte first:

| Byte | Followed by | Effect |
|---|---|---|
| 1 | `u32` row, `u32` column | moves the cursor, both count from 0 |
| 2 | character, colour | sets the colour of letters, draws |
| 4 | character, colour | sets the colour of the ground, draws |
| 6 | character, colour, colour | sets letter and ground, draws |
| other | | a character in the colours that are set |

A colour is a byte without meaning (0 or FF in files), then red, green, blue. Both colours are black at the start. After the last
column the next row begins. Cells nothing was drawn to are black.

- Width: TInfo1 of SAUCE if its data type is 1 and it is not 0, else 80. Height: down to the last row with a character.
- If the byte at the length SAUCE states is `1A`, the data ends there.
- Font and cells of 9 dots: SAUCE says it as for Binary Text, else `IBM VGA`, 8 dots. The shapes of `IBM VGA` are those of the
  VGA for the width of the cell, 8 or 9 dots.

## Reading and writing here

- 3 and 5 as commands are refused: PabloDraw takes them for 2 and 4, libansilove for characters, and no file has them.
- Characters 1 to 6 are written behind a command 2. PabloDraw draws them; libansilove leaves out 1, 2, 4 and 6, so a picture
  gets them only where they fit exactly.
- After a move libansilove makes the picture one row less high than what it draws, and the last row is missing.
- A cell gets the character and the two colours that leave the least square error. A screen that was drawn comes back as it was.
- 28 characters have other shapes in the font libansilove has, which is that of another VGA. A picture gets them only where they
  fit exactly.
- Written files have a command for every change of colour, no moves, and SAUCE with file type 8, the width and the height.
- A cursor beyond the width is refused, and so is a screen of more than 65536 cells of which fewer than one in 64 were drawn.

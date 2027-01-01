# X-Face (`.xface`)

Read and write. The black and white portrait of 48x48 pixels that mails and news articles carry in the header field `X-Face:`.

```text
X-Face: $rzh@S>D6RDNzNP=1F~GI@Z;PiJ:pR]J~$]47qKMxE\!VcC%l.|QI*]AqKzl&%d}{s@%8<0
 _iU&uf8Eg!4be`h[r.,(>%n:+=^,qMGa"YODRVH=v+/rqD`KrLgO4f#2F/d`ay@i7'UHRh.ED
```

## Sources

- **Rung 1:** [FFmpeg](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/xface.c) (LGPL-2.1-or-later): `xface.c`, `xfacedec.c`, `xfaceenc.c`.
- compface 1.5.2 by James Ashton, the original, for the lines of a written field and as an oracle.
- 218 different X-Face fields from the archives of GNU mailing lists, 2002 to 2005.

## Text

- The digits are `!` to `~`, for 0 to 93, the most significant one first. They are one number, N. A face takes at most 666 of them.
- Blanks and line ends between the digits say nothing. A zero byte may end the file; FFmpeg writes one.
- The digits stand alone, as `compface` writes them, or behind `X-Face:`, in capitals or small letters. A line that starts with this name
  starts the next face.

## Layers

```mermaid
flowchart LR
  T[digits] --> N[number N] --> M[wrong guesses, 1 bit a pixel] --> P[pixels]
  P -. guess from the 12 pixels before .-> M
```

### Number to wrong guesses

The picture is nine squares of 16x16, row by row. A decision takes the lowest byte of N, b = N mod 256. It is the one whose range holds b;
then N = ⌊N / 256⌋ · width + (b − start).

| Square | full | mixed | empty |
| --- | --- | --- | --- |
| 16x16 | 255, width 1 | 0, width 251 | 251, width 4 |
| 8x8 | 255, width 1 | 0, width 200 | 200, width 55 |
| 4x4 | 223, width 33 | 0, width 159 | 159, width 64 |
| 2x2 | 0, width 131 | – | 131, width 125 |

- *Empty* has no wrong guess. *Full* has one in every 2x2 pixels, and the patterns of these follow, quarter by quarter. *Mixed* is every other
  square, and its quarters follow: top left, top right, bottom left, bottom right.
- A pattern is the sum of 1 top left, 2 top right, 4 bottom left and 8 bottom right:

| Pattern | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 | 11 | 12 | 13 | 14 | 15 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| start | 0 | 38 | 152 | 76 | 165 | 178 | 230 | 114 | 191 | 204 | 236 | 217 | 242 | 248 | 253 |
| width | 38 | 38 | 13 | 38 | 13 | 13 | 6 | 38 | 13 | 13 | 6 | 13 | 6 | 5 | 3 |

N is 0 behind the last decision. The writer starts from 0 and takes the decisions in reverse: N = ⌊N / width⌋ · 256 + start + N mod width.

### Wrong guesses to pixels

A pixel is black if its guess is black and right, or white and wrong. The guess comes from up to 12 pixels before it, which form the index
of a table, first pixel in the top bit, in this order:

```text
1 4 7 9 11
2 5 8 10 12
3 6 *
```

- Row 0 and column 0 are left out of the index, but column 48 is in it: it is column 0 of the next row.
- There is a table for columns 1, 2, 47 and the others, each for rows 1, 2 and the others; `XFacePredictor.cs` has them. The tables for
  column 48, which the sources have too, are never used.

## Reading and writing here

- Any digits at all give some picture. Read are only those that N ends with at 0, and that come out again when the picture is written; others
  are damaged and refused. Leading `!` are zeros and may be there. Of the 218 fields 4 are refused: their senders had doubled every `\` or `%`,
  and `uncompface` shows noise for them.
- A file without `X-Face:` has no signature and is found by its extension.
- Written: black is what is darker than middle grey, in a picture of 48x48 pixels; other sizes are refused. Lines are those of `compface`, 71
  digits in the first and 78 in the others, each behind a blank, with the name of the field if it was there or there are several faces.

## Not read

- The field `Face:`, which holds a PNG picture in Base64, and whole mails with other fields.

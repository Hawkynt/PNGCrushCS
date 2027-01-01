# Amiga bitmap font (`.font` and its size files)

A font of AmigaOS is a contents file, `topaz.font`, and a folder beside it with one file for each size, `topaz/11`. All
numbers are big-endian, texts are Latin-1.

```mermaid
flowchart LR
  A["topaz.font<br/>0F00, entries"] --> B["topaz/8<br/>size file"]
  A --> C["topaz/11<br/>size file"]
  C --> D["planes, places,<br/>spacing, kerning, colours"]
```

## Contents file

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 2 | `0F00`; `0F02` if entries may have tags; `0F03` for outline fonts, which are refused |
| 2 | 2 | number of entries |
| 4 | 260 each | entries |

| Offset in the entry | Size | Field |
| ---: | ---: | --- |
| 0 | 256 | path of the size file from the folder of the contents file, ended by a zero byte |
| 256 | 2 | height |
| 258 | 1 | style |
| 259 | 1 | flags |

With `0F02` the last two bytes of the path hold the number of tags, the end mark counted. The tags, 8 bytes each (number,
value), stand at the end of the path field; the end mark lacks its last two bytes, which are that number. Known tag:
`80000001`, dots per inch, across in the high half and down in the low half.

AmigaOS ignores case in names, so a size file is also found under a name in other case. Packages that were renamed or packed flat
have it in a folder named like the contents file, or beside it; it is looked for there next. Paths that lead out of the folder are not
followed. Sizes without a file, or whose glyphs have no width, are left out; a font without any other is refused. The last entry may be cut off behind its path.

## Size file

A program file with a single hunk.

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 4 | `000003F3` |
| 4 | 4 | 0, no libraries |
| 8 | 12 | 1 hunk, the first is 0, the last is 0 |
| 20 | 4 | size of the hunk in units of 4 bytes; the top two bits ask for a kind of memory |
| 24 | 4 | `000003E9` code or `000003EA` data |
| 28 | 4 | size of the hunk in the file in units of 4 bytes |
| 32 | | the hunk |
| | | relocations: `000003EC`, number, hunk 0, offsets of 32 bits, 0 |
| | 4 | `000003F2`, end |

Some files have short relocations instead, `000003F7` with 16 bits for each number. What is behind the hunk says nothing about
the font. Every pointer of the hunk counts from its start.

| Offset in the hunk | Size | Field |
| ---: | ---: | --- |
| 0 | 4 | `70FF4E75` or similar: two instructions that end the program if somebody starts it |
| 4 | 14 | list node; type 12 at 12, pointer to the name (26) at 14 |
| 18 | 2 | `0F80` |
| 20 | 2 | revision |
| 22 | 4 | 0 |
| 26 | 32 | name |
| 58 | 20 | message; type 12 at 66, pointer to the name at 68 |
| 78 | 2 | height |
| 80 | 1 | style: 1 underlined, 2 bold, 4 italic, 8 extended, 40 colour font, 80 has tags |
| 81 | 1 | flags: 1 from ROM, 2 from disk, 4 right to left, 8 for tall pixels, 10 for wide pixels, 20 proportional, 40 designed, 80 removed |
| 82 | 2 | nominal width |
| 84 | 2 | baseline, counted in rows from the top |
| 86 | 2 | by how many pixels bold text is smeared |
| 88 | 2 | users; 0 |
| 90 | 1 | first character |
| 91 | 1 | last character |
| 92 | 4 | pointer to the bitmap |
| 96 | 2 | bytes in a row of the bitmap |
| 98 | 4 | pointer to the places |
| 102 | 4 | pointer to the spacing, or 0: every character is as wide as the nominal width |
| 106 | 4 | pointer to the kerning, or 0: none |

The bitmap holds all glyphs side by side, top row first, leftmost pixel in the top bit. Each table has an entry for each
character and one more for the glyph of all missing ones:

| Table | Entry |
| --- | --- |
| places | column of the first pixel, 16 bits; width, 16 bits |
| spacing | signed 16 bits: how far the pen moves |
| kerning | signed 16 bits: how many pixels stay free in front of the glyph |

Some fonts have no entry for missing characters. It is taken for absent where it would reach into another table or past the hunk.
Spacing and kerning may end up to two numbers too early; those count as 0. Pixels right of the
bitmap are clear.

## Colour font

With style bit 40 the hunk goes on:

| Offset in the hunk | Size | Field |
| ---: | ---: | --- |
| 110 | 2 | 1 own colours, 2 even greys, 4 smoothed edges |
| 112 | 1 | number of planes, 1 to 8 |
| 113 | 1 | colour that the pen replaces, or 255 |
| 114 | 1 | lowest colour |
| 115 | 1 | highest colour |
| 116 | 1 | planes of the screen that the planes of the font go to, one bit each |
| 117 | 1 | what goes to the other planes of the screen, one bit each |
| 118 | 4 | pointer to the colours, or 0 |
| 122 | 32 | pointers to the planes, lowest bit first; only as many as there are planes count |

The colours are 2 bytes of 0, 2 bytes with their number and a pointer to them; a colour is `0RGB` with 4 bits each. The pointer at
92 is that of the first plane.

## Picture

Each size is a picture: 16 characters to a row in the order of their codes, then the glyph for missing characters if it has any
width. A cell is the smallest box that all glyphs fit in, each moved by its kerning. Fonts of one plane without colours are white
on black, colour fonts have their own colours, and where there are none, greys from the lowest colour to the highest.

## Writing

The picture of a sheet becomes a font of one size. Its cells are found as for PSF fonts, with at most 256 characters in a bitmap of
65535 columns. Up to 224 characters start at code 32, more at 0; all have the width of the cell. Black and white pictures become a
plain font, others a colour font with up to 256 colours of 4 bits a channel, the most frequent one as colour 0, which AmigaOS leaves
transparent. Under a name with `.font` the contents file is written with the size file in a folder of the same name; under any other name,
or to memory, the size file alone.

## Not verified

For want of files: tags, data hunks, several glyph directions, planes that go elsewhere than in order, colour fonts without a
table of colours.

## References

- [Graphics Library and Text](https://wiki.amigaos.net/wiki/Graphics_Library_and_Text), AmigaOS documentation
- [Just Solve the File Format Problem](http://fileformats.archiveteam.org/wiki/Amiga_bitmap_font)

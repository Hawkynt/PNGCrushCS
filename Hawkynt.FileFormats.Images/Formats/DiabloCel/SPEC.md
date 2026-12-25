# Diablo / Hellfire CEL (`.cel`) and CL2 (`.cl2`)

Issue #753. Blizzard North's sprite formats of Diablo and Hellfire: CEL for items, the interface,
fonts and level tiles; CL2 for monsters, players and missiles. Both read and written, one image a
frame. The formats `DiabloCel` and `DiabloCl2` share the code in this folder.

## Provenance

Rung 1 (specification, public domain): savagesteel's `d1-file-formats` write-ups `PC-Mac/CEL.md`,
`CL2.md` and `MIN-TIL.md` (Unlicense). The C# was written from them; no code was converted.

Oracle: DevilutionX's `devilutionx-graphics-tools` (`cel2clx`, `cl22clx`, `clx2png`; Unlicense,
commit 6b83a2b), built locally. Their output for the hand-built test files is embedded in the tests.
The 524 CEL and CL2 files of the Diablo shareware `spawn.mpq` (extracted locally with StormLib,
never committed) were read here and transcoded by those tools with the widths this reader found: all 219
non-tile CELs and 305 CL2s give identical pixels; the two tile CELs (`town.cel`, `l1.cel`) decode
into tiles that join up into floors and walls. DevilutionX and d1-graphics-tool (GPL) were not consulted.

## Frame tables (little-endian)

Either one table — `u32 count`, `count + 1` offsets, the last equal to the file size, frames in
between — or a list of group offsets (its size is the first word) each leading to such a table,
whose offsets count from the group's start. Group tables usually sit together with the frames of
all groups after them. Monster and player CL2 files have eight groups, one a direction; some CEL
files (towners) are grouped the same way.

A frame may start with a five-word header (first word 10): offsets of the 32-line blocks from the
bottom, 0 where the frame has no such block. CL2 frames always have it.

## Pixels

Frames are stored bottom line first.

- CEL: `0x00-0x7F` that many palette indices follow; `0x80-0xFF` 256 minus it transparent pixels.
  No run crosses a line end.
- CL2: `0x01-0x7F` transparent pixels (may continue on the next line); `0x80-0xBE` one index
  repeated 0xBF minus it times; `0xBF-0xFF` 256 minus it indices follow. Opaque runs stay on their line.

## Width

The files do not store it; the games know it. Here: from the frame header when the frame has a
second 32-line block (pixels of the first block / 32). Otherwise, in this order: a width a frame
header of the same file gave, if the frame's runs allow it; the smallest width every such frame of
the file allows; the smallest width the frame allows on its own. A width is allowed when it divides
the pixel count and keeps every run (CEL) or every opaque run (CL2) on its line.

This is a guess wherever no header says it: a frame of at most 32 lines whose lines repeat a
pattern (say, a gap every 5 pixels) is also valid at a fraction of its width. Frames this writer
writes have the same limit; frames of more than 32 lines always come back at their width.

## Level tiles

The level CELs (`town.cel`, `l1.cel`...) hold 32x32 frames without frame headers, whose encoding
the level's MIN file names. Read by path, the `.min` and `.til` of the CEL's name beside it are
used (`l1.cel` with `l1.min` and `l1.til`).

- MIN: sub-tiles of 10 (dungeon, catacombs, caves, Hellfire's nest and crypt; 64x160 pixels) or 16
  (town, hell; 64x256) little-endian words, from the top left frame to the bottom right, two a row.
  A word's top four bits are the frame's type (0–5), its low twelve bits the frame number plus one,
  0 for a transparent square. The size is the one that divides the file and names only frames the
  CEL has and types 0–5; when both do, 16 for a file named `...town` or `...l4`, else 10.
- TIL: tiles of four words, each a sub-tile number, drawn at (32, 0), (64, 16), (0, 16) and
  (32, 32) of a 128-pixel-wide tile (192 or 288 high), later ones over earlier ones.
- The pictures are the frames, then every sub-tile, then every tile.
- A frame's type is the one the first sub-tile naming it gives, when the frame has that type's size;
  otherwise, and without a MIN file, it is told from its size and zero padding:

- 0x400 bytes: type 0, 32x32 indices.
- 0x220 bytes: types 2/3, floor triangles; lines (bottom up) of 2, 4 ... 32, then 30 ... 2, 0
  opaque pixels, transparent on the left (2) or right (3). Lines of 2 mod 4 pixels carry two zero
  bytes, before the pixels for type 2 and after them for type 3.
- 0x320 bytes: types 4/5, wall bottoms: the same lower half, then 16 full lines.
- Anything else: type 1, CEL runs 32 wide.

Without a MIN file a file without frame headers whose frames are not all CEL runs is taken as a tile
file.

## Palette

A `.pal` is 256 RGB triplets, 768 bytes, eight bits a component. Reading from a file looks for a
`.pal` of the sprite's name, then `diablo.pal`, `town.pal`, `default.pal` in the same folder.
Without one the VGA default palette stands in: shapes are right, colours are not the game's.
Writing from a picture quantises to 256 colours and writes the palette beside the file.

## Writing

Every frame with its five-word header, each line encoded on its own (so each 32-line block starts
a command), groups as read. CEL: runs of up to 127 indices or 128 clear pixels. CL2: fills for
three or more equal indices, literals up to 65, clear runs up to 127 that end at the line end.

A level tile CEL (one table, all frames level frames) is written as the games store it: no frame
headers, each frame in its type when its drawn pixels have that type's shape, else as type 1,
zero-padded to four bytes as the games' files are (a zero byte is an empty opaque run). Its
`.min` (each reference's type set to the type its frame was written in) and `.til` are written
beside it.

## Detection

No signature. Under `.cel` (shared with Autodesk, KiSS, Atari and greyscale CEL formats) and `.cl2`
(shared with Atari Paintworks) a file is taken when its table is consistent and every frame decodes.

## Refused

Tables or groups outside the file, offsets out of order, frames that are not whole lines of any
width, more than 2^26 pixels in all.

## Unverified

- Without its MIN file a level CEL's tile types are guessed from size and padding; a type-1 frame of
  exactly the square size (0x400 bytes) is misread as type 0. The shareware data has such frames:
  of the 3547 frames of `town.cel` and the 1119 of `l1.cel`, all named by their MIN files with one
  type each, the guess agrees with the MIN for all but 3 and 5 type-1 frames of 0x400 bytes; read
  with their MIN files these decode as CEL runs.
- The sub-tile and tile drawing follows `MIN-TIL.md`; no tool here draws them to compare against.
  The shareware town and dungeon sub-tiles and tiles were checked by looking at them.
- Width inference has no ground truth beyond the tools accepting it.

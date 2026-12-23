# STOS memory banks and Picture Packer

All integers are big-endian. Source rung 1: ported from the MIT-licensed [Deark STOS module](https://github.com/jsummers/deark/blob/master/modules/mbk.c)
and its [three-stream unpacker](https://github.com/jsummers/deark/blob/master/src/fmtutil-rle.c) (`fmtutil_decompress_stos_pictbank`),
Deark 1.7.3 at commit 316a2c5, cross-checked against the [Atari ST memory bank description](https://www.atari-wiki.com/index.php/STOS.MBK),
the [packed screen variant table](https://fileformats.archiveteam.org/wiki/STOS_packed_screen) and the
[abydos Picture Packer notes](https://snisurset.net/code/abydos/picturepacker.html). The writers are this package's own.

## Registry entries

| Entry | Extensions | Detected by |
| --- | --- | --- |
| `StosBank` | `.mbk`, `.pac` | `Lionpoubnk` with a non-zero bank number, type 0x81 and a sprite, icon or packed-screen identifier; a bare sprite bank's identifier with plausible offsets and counts; among the `.pac` formats, a bare packed screen's header |
| `StosPp1`, `StosPp2`, `StosPp3`, `StosDaj` | `.pp1`, `.pp2`, `.pp3`, `.daj` | extension only |

A bare packed screen is never claimed by magic: Picture Packer always stores resolution 1 and DAJ resolution 0, so only
the extension says which layout a file is in. A bare `.pac` is STOS's own packed screen and is read natively; for a bare
resolution-1 file without a Picture Packer extension Deark guesses PP1 instead.

## Bank

`Lionpoubnk` (10 bytes), a 32-bit bank number, then a 32-bit word whose top byte is the bank type and the rest a size,
payload at 18. Only type 0x81 (data) is read; its payload starts with an identifier: 0x19861987 sprites, 0x28091960
icons, 0x06071963 packed screen. Bank number 0 is an MBS bank set, whose layout neither source describes; other types and
identifiers (music, Maestro, character sets) hold no pictures. All of these are refused. The size word can exceed the
payload (demsprt1: 0x2200 for 8,512 bytes) and is not checked. A bare sprite bank or packed screen is the payload alone.
Header and payload are kept as stored, so an unchanged bank writes back byte for byte.

**Sprites.** Three descriptor-block offsets at 4, relative to byte 4, and three counts at 16, for low, medium and high
resolution. Each eight-byte descriptor: data offset relative to its block, width in words, height, hot spot X and Y. A
`PALT` block of sixteen palette words follows the descriptors at 22 + 8 × total count; without one, colour 0 is white and
the rest black. Each sprite's data is a one-plane mask, set bits hidden, then the 4, 2 or 1 word-interleaved foreground
planes. Hidden pixels keep their palette colour under zero alpha, as Deark leaves them. Sprites are listed low, medium,
high. The writer puts every sprite in one resolution's block, sets the empty blocks' offsets to the end of the data as
STOS does, and shares one palette reduced from every opaque pixel.

**Icons.** A count at 4, then 84-byte records: background colour at 6, foreground colour at 8, and at 10 sixteen rows of a
mask word (set bits shown) and a picture word. Set picture bits are black, unless the foreground colour is 0 and the
background is not, then white. The writer leaves both colours 0 and the remaining bytes zero, which is what Deark reads;
STOS's own use of those fields is unknown.

## Packed screen

Header: identifier at 0, resolution at 4 (0, 1 or 2), width in words at 10, lump count at 12, lines per lump at 16, flags
at 18, run and point stream offsets at 20 and 24, sixteen palette words at 38, picture stream at 70. Offsets are relative
to the identifier. AMOS picture banks share the identifier: a word at 14 of 1–6 with a word at 18 of 8 or more is AMOS
and refused.

Each stream starts with its stored initial value. For every eight output bytes one point bit, most significant first,
says whether the next run byte replaces the current one; each run bit says whether the next picture byte replaces the
current one; the picture byte is the output. The output is width-in-words × 2 × planes × lines bytes, ordered planes,
then lumps, then byte columns, then the lines of a lump. Every sample uses its streams exactly that far (Deark expands a
PP3 screen to twice the size and reads past its data, without ever showing the excess). A stream that runs into the next
one, or point bits too few for the size, is refused. Picture Packer files are padded to 256-byte sectors; parsed files
keep their bytes.

| Layout | Resolution word | Planes | Bits a pixel | Width | Height | Folding (Deark) |
| --- | --- | --- | --- | --- | --- | --- |
| Low | 0 | 4 | 4 | words × 16 | lines | none |
| Medium, PP2 | 1 | 2 | 2 | words × 16 | lines | none |
| High | 2 | 1 | 1 | words × 16 | lines | none |
| PP1 | 1 in `.pp1` | 2 | 4 | words × 8 | lines | of every four byte columns, the first two hold planes 0–1 and the next two planes 2–3 of the same pixels |
| PP3 | 1 in `.pp3` | 2 | 1 | words × 16 | lines × 2 | the first half of the columns are the even lines, the second half the odd; each 32 pixels take two columns of each plane |
| DAJ | 0 in `.daj` | 4 | 2 | words × 32 | lines | each pair of columns gives 32 pixels: planes 0–1 the first 16, planes 2–3 the next |

A Picture Packer file with resolution 0 or 2 is read as Low or High; a DAJ file with resolution 1 as Medium. PP1 and PP3
need an even word count. Palettes are ST nine-bit words, or STE twelve-bit when bit 3 of some nibble is used and no top
nibble is (Deark's rule). One-plane pictures are monochrome: black on white when colour 0 is black, otherwise inverted.

The writer stores a byte where it changes and a run byte where its bits change, picks the largest divisor of the line
count up to 40 as lines per lump, writes flags 3 for Picture Packer and 2 otherwise (what the samples hold), and zeros
the unknown words. Colours are reduced to the layout's count and rounded to the ST grid; one-plane pictures are split by
brightness. Widths must fill whole words (16 pixels; 32 for PP3 and DAJ) and PP3 needs an even height; anything else is
refused rather than resampled. A `.pac` target gets a bare low-resolution screen; `StosBankWriter` builds sprite, icon
and native screen banks.

## Observable behaviour

- Given each original file (nine Picture Packer pictures, five bare screens, two sprite banks of 18 and 37 sprites, two
  screen banks), when read, then every picture equals Deark's, and the file writes back unchanged (`StosSampleTests`,
  `STOS_SAMPLES`).
- Given pictures, sprites and icons written in every layout and resolution, when Deark reads them, then it sees what
  this reader sees (`StosDearkTests`, `DEARK`).
- Given a representable raster, when written and read, then the pixels agree; transparency survives in sprites and icons.
- Given bank sets, non-picture banks, misordered or exhausted streams, AMOS headers or unrepresentable geometry, then an
  InvalidDataException is raised. Ordinary PNG, JPEG or BMP data is refused by every reader.
- No generic writer oracle is claimed: the registry's writer-oracle sweep has no Deark runner.

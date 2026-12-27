# Brother PEC (stand-alone)

Issue #1088. Read and write. The same PEC section is embedded in every PES file; `PecSection`
here parses and writes it for both `PecFile` and `PesFile`.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `PecReader.py`, `PecWriter.py`, `PecGraphics.py`,
  `EmbThreadPec.py`. See `THIRD-PARTY-NOTICE.pyembroidery.txt`. The 65-entry thread chart and the
  blank 48x38 icon are copied exactly.
- Oracle: pyembroidery 1.5.1 reads every fixture and every file the writer produces.

## Layout (little-endian)

| Offset | Size | Field |
| ---: | ---: | --- |
| 0 | 8 | `#PEC0001` (stand-alone files only; PES points at the section that follows) |
| +0 | 3 | `LA:` |
| +3 | 16 | label, space padded |
| +19 | 1 | `\r` |
| +20 | 12 | spaces |
| +32 | 2 | `FF 00` |
| +34 | 1 | icon byte stride (6) |
| +35 | 1 | icon height (38) |
| +36 | 12 | spaces |
| +48 | 1 | colour changes = colour blocks - 1 |
| +49 | n | one Brother chart index per colour block |
| ... | | spaces up to +512 |
| +512 | 2 | `00 00` |
| +514 | 3 | stitch block length, from +512, including this 16-byte header |
| +517 | 3 | `31 FF F0` |
| +520 | 2 | design width |
| +522 | 2 | design height |
| +524 | 2 | `E0 01` |
| +526 | 2 | `B0 01` |
| +528 | | stitch records up to the stitch block length |
| | | blocks + 1 monochrome icons of stride x height bytes: the design, then one per block |

## Stitch records

- One byte per axis when bit 7 is clear: a signed 7-bit value (`0x40` and up are negative).
- Two bytes per axis when bit 7 is set: a signed 12-bit value in the low nibble and the next byte;
  `0x10` marks a jump, `0x20` a trim (pyembroidery reads trim as TRIM followed by a JUMP; a record
  with both flags is a plain JUMP).
- `FE B0 xx`: colour change (`xx` alternates 2, 1, ...).
- `FF 00`: end.
- Y points down; X then Y.

Icon bits are least significant bit first: bit `x % 8` of byte `y * stride + x / 8`.

## Behaviour

- After reading, a colour change between two blocks with the same chart index becomes a STOP and
  the repeated thread is dropped (pyembroidery's `interpolate_duplicate_color_as_stop`); a STOP is
  written back as a colour change repeating the index.
- Threads come from the 65-entry Brother chart, index modulo 65; index 0 is an unnamed black thread.
- Refused: no `#PEC0001`, a section or stitch block running past the file, a stitch block with no
  end, no stitches at all. Missing icons after the stitch block are tolerated (they are previews).
- The writer: labels of up to 16 characters; short records for stitches of -63..62 units, long
  ones otherwise, split into moves of at most 2047 units; a TRIM followed by a JUMP becomes one
  trim-flagged long move, a lone TRIM a zero trim-flagged move. Icons a read file carried are
  kept; missing ones (real files often hold only the design icon) are drawn as pyembroidery draws
  them (scaled into the blank frame, buffer 4 for the design and 5 per block).
- `FromRawImage` uses the shared embroidery digitizer with the 64 named chart threads.
- `IMultiImageFileFormat`: image 0 is the drawn design, images 1.. are the icons as black on
  white.

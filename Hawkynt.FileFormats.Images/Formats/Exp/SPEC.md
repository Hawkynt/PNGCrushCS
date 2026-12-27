# Melco Expanded (EXP)

Issue #1091. Read and write.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `ExpReader.py`, `ExpWriter.py`. See
  `THIRD-PARTY-NOTICE.pyembroidery.txt`.
- Oracle: pyembroidery 1.5.1 reads every fixture and every file the writer produces.

## Layout

No header, no colours: a sequence of two-byte records to the end of the file.

| Bytes | Meaning |
| --- | --- |
| `dx dy` (dx not `0x80`) | stitch by signed dx, signed dy; the file's Y points up |
| `80 01 dx dy` | colour change, then a jump by (dx, dy) where that is not (0, 0) |
| `80 02 dx dy` | stitch (pyembroidery: "shouldn't exist") |
| `80 04 dx dy` | jump |
| `80 80 dx dy` | trim; the move is ignored (writers put `07 00`) |

The issue's "0x80 0x02/0x04 jump/trim" is corrected by the sourcing notes and pyembroidery:
`80 04` is the jump, `80 80` the trim.

## Behaviour

- Detection by structure only (no magic): at least four whole records (a record cut off by the end
  of the peeked bytes is ignored), a jump (`80 02`/`80 04`) among the first four (every real file
  and every pyembroidery file jumps to its start there), and records the reader accepts (below).
  Otherwise the extension decides. Checked last (`FormatDetectionPriority(2000)`).
- Refused: an odd length (a cut record), an unknown escape, an escape without its move, a file with
  no stitches, a design larger than 1 m, and a file opening with the magic number of a JPEG, PNG,
  GIF, TIFF, RIFF, ZIP, PDF, Windows bitmap, PES, PEC, VP3, VP4 or DST (the format has no header of
  its own to tell it from them).
- The format names no threads, so every block is drawn from the shared fallback colours; a picture
  converted to EXP keeps its stitches, not its colours. A STOP is written as a colour change (the
  format has no stop); sequin drops become jumps.
- The writer splits moves into steps of at most 127 units (`80` cannot open a stitch record), puts
  a jump in front of a colour change that is not where the needle is, and writes nothing for END.
- `FromRawImage` uses the shared embroidery digitizer with the 64 named Brother chart threads.

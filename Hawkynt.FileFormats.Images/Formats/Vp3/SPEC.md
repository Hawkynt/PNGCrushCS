# Husqvarna Viking / Pfaff VP3

Issue #1089. Read and write.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `Vp3Reader.py`, `Vp3Writer.py`. See
  `THIRD-PARTY-NOTICE.pyembroidery.txt`.
- Oracle: pyembroidery 1.5.1 reads every fixture and every file the writer produces.

## Layout (big-endian)

Strings are a 16-bit length then the bytes: UTF-16BE in the file and design headers, UTF-8 in the
thread records.

```
"%vsm%" 00
string16  producer ("Produced by     Software Ltd")
00 02 00  int32 bytes to the end of the last design block
string16  file notes / settings
int32 x4  extents x 100: right, -top, left, -bottom
int32     stitch count, END excluded
00, colour block count (byte), 0C, 00
byte      design count (1)
design block:
  00 03 00  int32 bytes to its end
  int32 x2  centre x 100 (Y negated)
  00 00 00
  int32 x4  -half width, half width, -half height, half height (x 100)
  int32 x2  width, height (x 100)
  string16  design notes
  64 64, int32 4096, 0, 0, 4096
  "xxPP" 01 00
  string16  producer
  int16     colour block count
  colour block, repeated:
    00 05 00  int32 bytes to its end
    int32 x2  start position from the centre x 100 (Y negated)
    byte      colours in the thread (1), byte transition (0)
              per colour: int24 RGB, byte parts, int16 length
    byte      thread type, byte weight (05 28: rayon 40)
    string8 x3  catalogue number, description, brand
    int32 x2  block shift x 100 (Y negated)
    00 01 00  int32 bytes to the end of the stitches
    0A F6 00
    stitch bytes
    00
```

Positions are 1/1000 mm: the 0.1 mm unit times 100.

## Stitch bytes

| Bytes | Meaning |
| --- | --- |
| `dx dy` (dx not `0x80`) | stitch by signed bytes; Y points down |
| `80 01 dx16 dy16 80 02` | long stitch by signed 16-bit values (machines treat it as a move) |
| `80 02` | no effect (only seen after a long stitch) |
| `80 03` | trim |

## Behaviour

- Each colour block starts with a jump to its start position, but only where neither absolute
  coordinate is zero: pyembroidery tests `x != 0 and y != 0`, and its stitch list is the contract.
  Blocks after the first are preceded by a colour change.
- Kept on read and written back: producer, file and design notes, thread RGB, catalogue number,
  description, brand, type and weight, and every colour of a multi-colour thread (the last one is
  the thread colour, as pyembroidery reads it).
- Refused: no `%vsm%`, a block or string running past the file, a long stitch cut short, no
  stitches.
- VP3 has no jump record: inside a block a jump is folded into the next stitch, as pyembroidery
  does. A TRIM is `80 03`. pyembroidery also writes `80 03` for END; this writer writes only the
  TRIMs the list holds, so that a file read and written again (pyembroidery's, with its final trim,
  or one without) reads back the same.
- `FromRawImage` gives every horizontal run its own colour block (start position, one stitch), so
  that no travel is sewn; colours are kept exactly up to 65535 blocks. Positions sit 1/1000 mm right
  of and below the pixel so that no block start has a zero coordinate. A final empty block at the
  far corner keeps the canvas size.

# Husqvarna Viking / Pfaff VP4

Issue #1096. Read only.

## Provenance

- Rung 5: no specification, no reference decoder and no licensed writer exist. The layout below was
  derived from nine real Premier+ 2 files (Thingiverse 3328959, 3328972, 3329957, 3329961,
  3329962, 3329981, 3329982, CC BY 4.0), each published beside a VP3 of the same design.
- Oracle: the VP3 sibling, read by this package's pyembroidery-exact VP3 reader. Every sample gives
  the same stitches, trims and thread colours; the stitch count and extents the file states agree
  with what is read. Fields marked *hypothesis* are seen in every sample but not explained.
- No writer: the header's 20 bytes after the version, the design header and the background image
  record are not understood well enough to write a file Premier+ is known to accept.

## Layout (little-endian)

A chunk is a 4-byte tag, a 4-byte word (0 in every sample), a 32-bit payload length and the
payload. Strings are a 16-bit length then UTF-8 bytes.

```
"%Vp4%"
uint32    version (1)
20 bytes  identical in every sample (hypothesis: a format GUID and a check word)
"info"    nttn chunk (notes, see below)
          uint32 stitch count, uint32 colour blocks, uint16 designs (1)
          int16 x4  extents in 0.1 mm: min x, min y, max x, max y
byte 01   then "hoop": string hoop name, string machine/hoop family, byte 0,
          uint16 width, uint16 height (0.1 mm)
byte 01   then "bkgd": byte 0, byte 1, uint32 n, n bytes PNG (the artwork digitised), 24 bytes
"sbds"    uint16 design count, then per design an "sbdn" chunk:
            17 bytes (zero in every sample)
            "nttn" chunk
            byte group count, then that many "trns" chunks (a nested "sbdn" with a transform);
              skipped: the blocks that follow already hold every stitch
            uint32 colour block count, then per block:
              int16 x, int16 y  absolute start in 0.1 mm, Y down
              "thrd" chunk: string brand, string catalogue number, string name,
                            byte type (08), byte weight (0x28: 40), RGB, 00 00
              uint32 n, n stitch bytes
```

`nttn` holds a 16-bit count and that many tagged strings (`ntes`, `stgs`: 4-byte tag, string).

## Stitch bytes

| Bytes | Meaning |
| --- | --- |
| `dx dy` (dx not `0x80`) | stitch by signed bytes in 0.1 mm; Y points down |
| `80 01 dx16 dy16` | long stitch by signed 16-bit values (no closing `80 02`, unlike VP3) |
| `80 00 string` | stop with a message for the operator ("Put down the applique fabric") |
| `80 02` | no effect |
| `80 03` | trim |
| `80 04 chunk` | an `aplq` chunk (applique outline in float32 points), skipped |

The same design's VP3 has the same bytes, with big-endian long stitches followed by `80 02` and a
bare `80 00` where VP4 carries the message.

## Behaviour

- Each colour block starts with a jump to its start position; blocks after the first are preceded
  by a colour change. Unlike pyembroidery's VP3 reading, the jump is made even where a coordinate is
  zero. `80 00` becomes STOP (pyembroidery's VP3 reader ignores the bare `80 00`); its message is
  kept in `StopMessages`.
- Several designs (never seen) are read one after another, a colour change between them.
- Kept on read: thread RGB, brand, catalogue number, name; hoop name, family and size; stated stitch
  count and extents; the background PNG; the stop messages.
- Refused: no `%Vp4%`, a chunk or string running past its parent, an expected chunk missing, an
  escape other than the above, no stitches.

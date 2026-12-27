# Janome SEW

Issue #1099. Read only. Extension `.sew`.

## Provenance

- Rung 1, converted: pyembroidery 1.5.1 (MIT) `SewReader.py` and the 79-entry chart in
  `EmbThreadSew.py`. See `THIRD-PARTY-NOTICE.pyembroidery.txt`. libembroidery's `format-sew.c`
  (zlib) was read for comparison: its reader treats `80 10` as the end and its writer emits a
  JEF-style header that matches none of the samples, so neither was followed.
- Oracle: pyembroidery 1.5.1.

## Layout (little-endian)

| Offset | Size | Field |
| ---: | ---: | --- |
| 0x00 | 2 | thread count `n` |
| 0x02 | 2n | Janome chart indices (read modulo 79, as pyembroidery does) |
| ... | | not described; differs between every producer of the samples (preview/hoop data) |
| 0x1D78 | | stitch records |

Records: two signed bytes `dx, dy` (Y stored upward) for a stitch, or `0x80, control, dx, dy`:
an odd control is a colour change (its distance ignored), `0x02`/`0x04` a jump, `0x10` a stitch;
anything else, or an escape with nothing after it, ends the design. Most writers end with `80 10`
as the last two bytes.

## Behaviour

- Detection: whole files only. The colour table has to index the chart without wrapping, and the
  stitches have to open with an escape (every sample) or the file end with `80 10`.
- Refused: files shorter than 0x1D78, a colour table that runs into the stitch area, no stitches.
- No writer: the header area between the colour table and 0x1D78 is undocumented and differs per
  producer, and no free writer exists to check one against (libembroidery's is not a SEW writer).

## Verification

- Five real files (Embroidermodder `Star.SEW`, zlib; EmbroidePy `random1-wilcom`,
  `random2-premier`, `scene-me`, `spiralb0`, MIT): stitch list and threads (colour, name, catalogue
  number) equal pyembroidery's; the drawings match the PES pyembroidery converts each file to.

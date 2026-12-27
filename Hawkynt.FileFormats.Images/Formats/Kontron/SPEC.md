# KONTRON / PV image (IMG)

Issue #727. Read; write the two layouts below. The `.img` files of Kontron image-analysis systems
(IMCO, IBAS) and of Zeiss microscopes, as the DOS viewer PV (W. Wiedmann) reads and writes them.

## Provenance

- **Rung 2, layout only:** GrafX2 `src/fileformats.c` (`Test_IMG`, `Load_IMG`, `Save_IMG`) and
  `src/loadsave.h` (`T_IMG_Header`), GPL-2.0-only. Read for the layout; no code taken. GrafX2 says
  of it "IMG format taken from PV (c)W.Wiedmann".
- **Rung 4:** the PV documentation (archived `pveinfo.htm`, section 4.1a): "IMG is also a common
  extension for Kontron image analysis. Both formats are comparable apart from some special
  features. Kontron might have more than one image in one file but it does not include a color
  table." Section 4.2a: PV writes "Kontron compatible images" without a colour table.
- No sample file and no runnable reader were found. Everything marked *hypothesis* below follows
  from the PV text only.

## Layout

| Offset | Size | Field |
|---|---|---|
| 0 | 6 | magic `01 00 47 12 6D B0` |
| 6 | 2 | width, little-endian, not 0 |
| 8 | 2 | height, little-endian, not 0 |
| 10 | 118 | not understood; GrafX2 writes zeros, `FF` at 14, the length of a signature text at 32..33 (16-bit little-endian) and the text from 33 |
| 128 | 768 | colour table: 256 x red, green, blue, 8 bits each (Zeiss / PV files) |
| 128 or 896 | width x height | 8-bit samples, rows top to bottom, no padding |

- **With colour table** (the layout GrafX2 reads and writes): samples at 896.
- **Without colour table** (Kontron, *hypothesis*): samples straight after the header at 128, shown
  as greys; more images of the same size may follow one another.

Which layout a file has is not stated in the header. The reader decides by size: with `n = width x
height`, a file whose length minus 896 is a positive multiple of `n` has a colour table; otherwise one
whose length minus 128 is a positive multiple of `n` has none; otherwise it is refused. Bytes after
the last whole image of a file with a colour table are kept.

## Writing

Indexed pictures with colour as the GrafX2 layout (colour table, header field 14 `FF`, no signature
text); everything else as greys without a colour table, one image after another for several pages.
A file read is written back byte for byte, its 118 unexplained header bytes included.

## Relation to Zeiss BIVAS

The repository's `ZeissBivas` reader (`.dta`, a 12-byte width/height/depth header) has no source
and does not read these files; Just Solve's note that KONTRON is related to Zeiss BIVAS refers to
this header family, which PV calls the Zeiss IMG format.

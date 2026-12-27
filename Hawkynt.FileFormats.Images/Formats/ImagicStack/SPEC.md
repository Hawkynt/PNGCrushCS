# IMAGIC image stacks and volumes

Image Science's IMAGIC format, also written by EMAN2, SPARX and others. Source: Image Science,
*IMAGIC Formats and Conventions* (IMAGIC-4D header page) and the older *IMAGIC-5 header format*
page. EMAN2's `imagicio2.cpp` (BSD) agrees on every word used here.

## Files

Always a pair with one name: `name.hed` (header records) and `name.img` (densities, raw).

## Header record

`NBLOCKS` blocks of 256 four-byte words per section; words are numbered from 1 (IDAT1 = int,
DAT1 = float). The byte order is the machine's; it is the order in which `NBLOCKS` (and `IMN` of
the first record, 1) read as small positive numbers. `REALTYPE` names the machine:
33686018 (0x02020202) Linux/Unix/Mac/Windows, little-endian IEEE; 67372036 (0x04040404) SGI/Sun/HP/IBM,
big-endian IEEE; 16777216 VAX/VMS (VAX floats, not read here).

| Word | Name | Use |
|---|---|---|
| 1 | IMN | location number 1, 2, ... |
| 2 | IFOL | sections following; in the first record, the count − 1 |
| 4 | NBLOCKS | header blocks per section (1 usually) |
| 5–10 | CMONTH CDAY CYEAR CHOUR CMINUT CSEC | creation time (EMAN2 counts months from 0) |
| 11 | RSIZE | section size in bytes (EMAN2 writes pixels) |
| 13 | IXLP | lines per section (height) |
| 14 | IYLP | pixels per line (width) |
| 15 | TYPE | four characters, below |
| 18, 19, 22, 23 | AVDENS SIGMA DENSMAX DENSMIN | densities of the section |
| 30–49 | NAME | 80 characters |
| 61 | IZLP | planes per volume (1 for 2-D) |
| 62 | I4LP | objects: images of a stack or volumes |
| 65–67 | ALPHA BETA GAMMA | Euler angles |
| 68 | IMAVERS | IMAGIC version yyyymmdd |
| 69 | REALTYPE | machine stamp, above |
| 123 | PIXSIZE | Å per pixel |
| 200–256 | HISTORY | 228 characters |

A volume is a stack of sections, each with its own record; the 3-D values (IZLP, I4LP) count in
the first record.

## Densities

| TYPE | Sample |
|---|---|
| PACK | unsigned byte |
| INTG | 16-bit signed |
| LONG | 32-bit signed |
| LRGE | 64-bit signed |
| REAL | 32-bit float |
| DBLE | 64-bit float |
| COMP | two REAL, real part first |
| RECO | IMAGIC-5 only: complex with 0 imaginary part; read as COMP (hypothesis: no reader to check it against) |

The first pixel is the top-left one; line by line, section by section, volume by volume.

## What this package does

- Reads both byte orders, any NBLOCKS up to 64, every type above; every section is a page. Stacks
  whose sections differ in size or type are refused. The header records and trailing .img bytes are
  kept and written back.
- Writes PACK for 8-bit pictures, REAL for everything else, little-endian with REALTYPE 33686018;
  kept records keep everything but IMN, IFOL, NBLOCKS, IXLP, IYLP, TYPE, REALTYPE, IZLP and I4LP.
- Detection: the first record has to add up (IMN 1, NBLOCKS 1–64, a TYPE, a time, sizes, REALTYPE).
  `.hed` is shared with Hi-Eddi, `.img` with many formats: a `.img` is taken for IMAGIC only when the
  `.hed` beside it is an IMAGIC header.

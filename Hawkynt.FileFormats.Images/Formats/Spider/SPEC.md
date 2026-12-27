# SPIDER image, volume and stack (`.spi`, `.spider`)

Issue #738. Read and write. SPIDER (Wadsworth Center) keeps 2-D images, 3-D volumes, their Fourier
transforms and stacks of them as 32-bit floating-point numbers behind a header of the same numbers.

## Provenance

- **Rung 3, the format's owner:** [Format of 2D and 3D image files](https://spider-em.github.io/SPIDER/docs/image_doc.html)
  (header words, LABREC/LABBYT, IFORM, simple files, stacks and indexed stacks) and
  [Fourier formats](https://spider-em.github.io/SPIDER/docs/fourier.html) (record length and the order of
  the coefficients). The layout below is taken from these two pages.
- **Rung 1, read for agreement:** Pillow `SpiderImagePlugin.py` (MIT-CMU) for the byte-order test and the
  plausibility rule; EMAN2 `libEM/io/spiderio.cpp` (BSD option of its BSD/GPL licence) for what is written
  in a new header (IREC, IMAMI, LABBYT). No code was taken from either: the documentation says all of it.
- **Rung 2, oracle only:** Bio-Formats `SpiderReader.java` (GPL). Run, not copied.

## Layout

Every number is a 4-byte IEEE float in one byte order for the whole file; header integers are floats
with no fraction. There is no byte-order flag. The order is the one in which words 1, 2, 5, 12, 13, 22
and 23 are whole numbers, IFORM is one of the six forms and LABBYT = LABREC x LENBYT.

| Word | Name | Meaning |
| --- | --- | --- |
| 1 | NZ | slices (1 for an image; -1 in some old images) |
| 2 | NY | rows |
| 3 | IREC | records of one image including its header, LABREC + NY x NZ |
| 5 | IFORM | 1 image, 3 volume, -11/-12 2-D Fourier of odd/even NX, -21/-22 3-D Fourier |
| 6-10 | IMAMI, FMAX, FMIN, AV, SIG | statistics, valid when IMAMI = 1 |
| 12 | NX | numbers per row (record length / 4) |
| 13 | LABREC | header records, ceil(1024 / (4 x NX)) |
| 14-21 | IANGLE, PHI, THETA, GAMMA, XOFF, YOFF, ZOFF, SCALE | |
| 22 | LABBYT | header bytes, LABREC x LENBYT (at least 1024) |
| 23 | LENBYT | record bytes, 4 x NX |
| 24 | ISTACK/MAXINDX | 0 simple file; > 0 stack; < 0 indexed stack with -MAXINDX index slots |
| 26 | MAXIM | overall stack header: highest image number used |
| 27 | IMGNUM | stacked image header: this image's number, 0 when unused |
| 28 | LASTINDX | overall indexed-stack header: highest index used |
| 31-37 | KANGLE, PHI1 ... PSI2 | further angles |
| 38-43 | PIXSIZ, EV, PROJ, MIC, NUM, GLONUM | |
| 101-104 | PSI3, THETA3, PHI3, LANGLE | |
| 212-214 | CDAT | 11 characters, e.g. `27-MAY-1999` |
| 215-216 | CTIM | 8 characters, e.g. `09:43:19` |
| 217-256 | CTIT | 160 characters |

- **Simple file:** header (LABBYT bytes), then NZ slices of NY rows of NX numbers.
- **Stack:** overall header (ISTACK > 0), then MAXIM times an image header of LABBYT bytes followed by
  NX x NY x NZ numbers. The image headers repeat NX, NY, NZ and IFORM and have ISTACK = 0.
- **Indexed stack:** as a stack, with ceil(MAXINDX / NX) records of index after the overall header.
- **Fourier:** NX is the record length, NX + 1 for an odd and NX + 2 for an even real size, so always
  even. Each row holds NX / 2 complex numbers, real part first; coefficient (0, 0, 0) comes first.

## This package

- Reads all three kinds of file, all six forms, both byte orders. An image with IMGNUM = 0 in a stack is
  kept, as an unused slot.
- Every slice of every image is a page of `IMultiImageFileFormat`, the slices of the first image first.
  A Fourier slice is shown by the magnitude of its NX / 2 coefficients per row.
- Pictures: numbers that are all whole and lie in 0..255 are shown as 8-bit grey, in 0..65535 as 16-bit
  grey; anything else is spread over 16 bits between the lowest and highest number of the whole file.
  `SPIDER.DataType`, `SPIDER.Lowest` and `SPIDER.Highest` text entries carry the range, so a picture saved
  as a 16-bit PNG comes back as the same numbers.
- Header words are kept, so angles, offsets, pixel size, statistics, date, time and title survive a
  rewrite. The writer recomputes NZ, NY, IREC, IFORM, NX, LABREC, LABBYT, LENBYT, ISTACK, MAXIM and
  IMGNUM; it writes the byte order it read (little-endian for new files). Indexed stacks keep their index
  records as read.
- IREC is written as LABREC + NY x NZ, as the documentation and EMAN2 have it. Bio-Formats 9.0.0 reads
  such files with a header before every slice; it reads them right once IREC = NY (Pillow's choice).

## Checked against

`Tests/.../Formats/Spider/Fixtures`: `hopper.spider` from Pillow's tests, one file Pillow wrote, and
files laid out with numpy after the documentation (`make_fixtures.py`). `expected.tsv` holds what was put
in and which readers read exactly that (`capture_oracle.py`): Pillow 13.0.0 for 2-D images and stacks,
Bio-Formats 9.0.0 for everything but a stack of volumes (with IREC = NY where it needs it).

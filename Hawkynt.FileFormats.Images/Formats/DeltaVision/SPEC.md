# DeltaVision (`.dv`, `.r3d`, `.r3d_d3d`)

Issue #717. Read and write. DeltaVision microscopes (Applied Precision, later GE) store their stacks in the
Priism/IVE variant of the MRC format: a 1024-byte header, an extended header with numbers for every section,
then the sections, each one plane of one z, wavelength and time.

## Provenance

- **Rung 3, the format's owner:** UCSF Priism/IVE,
  [Priism MRC header](https://web.archive.org/web/20190129090815/http://www.msg.ucsf.edu/IVE/IVE4_HTML/priism_mrc_header.html)
  (byte table) and
  [IM reference, image header chapter](https://web.archive.org/web/20190129061250/http://www.msg.ucsf.edu/IVE/IVE4_HTML/IM_ref2.html)
  (extended header, pixel data types, image sequences, sub-resolution data). The layout below follows these.
- **Rung 1, read for agreement:** [mrc](https://github.com/tlambert03/mrc) `src/mrc/mrc.py` (BSD-3, Sebastian
  Haase, Talley Lambert): the header record, the 1 KiB rounding of the extended header and pixel type 0 as
  unsigned. No code was converted; its writer made the fixtures and its reader is an oracle.
- **Rung 2, oracle only:** Bio-Formats `DeltavisionReader.java` (GPL). Run, not copied. It supplied the
  display convention (origin in the lower left corner) and the `MAP` test that tells MRC2014 apart.

## Layout

All numbers in one byte order. The order is the one in which the 16-bit `dvid` at byte 96 reads -16224
(`0xC0A0`); there is no other flag. Byte offsets from 0:

| Offset | Type | Field |
| --- | --- | --- |
| 0, 4, 8 | i32 | NumCol, NumRow, NumSections |
| 12 | i32 | PixelType: 0 unsigned byte, 1 int16, 2 float32, 3 complex int16, 4 complex float32, 5 int16 (EM tomography), 6 uint16, 7 int32 |
| 16-39 | i32 x 6 | mxst, myst, mzst, mx, my, mz |
| 40-63 | f32 x 6 | dx, dy, dz (pixel spacing), alpha, beta, gamma |
| 64-75 | i32 x 3 | column, row and section axes |
| 76-87 | f32 x 3 | min, max, mean of wavelength 1 |
| 88 | i32 | nspg |
| 92 | i32 | next: bytes of extended header |
| 96 | i16 | dvid = -16224 |
| 98 | i16 | nblank |
| 100 | i32 | ntst (first time index) |
| 104 | 24 bytes | blank |
| 128, 130 | i16 | NumIntegers, NumFloats per section in the extended header |
| 132, 134 | i16 | sub (resolutions), zfac |
| 136-159 | f32 x 6 | min/max of wavelengths 2, 3, 4 |
| 160-170 | i16 x 6 | image type, lens, n1, n2, v1, v2 |
| 172-179 | f32 x 2 | min/max of wavelength 5 |
| 180, 182 | i16 | NumTimes, ImgSequence: 0 ZTW, 1 WZT, 2 ZWT |
| 184-195 | f32 x 3 | x, y, z tilt |
| 196 | i16 | NumWaves |
| 198-207 | i16 x 5 | wavelengths in nm |
| 208-219 | f32 x 3 | z0, x0, y0 origin |
| 220 | i32 | NumTitles (0-10) |
| 224-1023 | 10 x 80 chars | titles |

- **Extended header:** `next` bytes after the header. Section k has NumIntegers 4-byte integers, then
  NumFloats 4-byte floats, at (k)(NumIntegers + NumFloats) x 4. `next` may be larger than needed (mrc
  rounds it to 1 KiB) or 0 while the counts are set.
- **Sections:** NumCol x NumRow samples each, rows in order, behind the extended header. With nw waves and
  nt times, nz = NumSections / (nw x nt), and section s is
  - ZTW: s = z + nz (t + nt w)
  - WZT: s = w + nw (z + nz t)
  - ZWT: s = z + nz (w + nw t)
- Sub-resolution sets (sub > 1) and anything else after the sections are kept as bytes.

## This package

- Reads both byte orders, pixel types 0-7, all three sequences, up to any number of wavelengths (the
  header has ranges for five). 4-bit pixels (type 101) are refused by name.
- Every section is a page, in file order; `SectionOf` and `CoordinatesOf` turn a section into z,
  wavelength and time and back. A page is drawn with its first row at the bottom, as Bio-Formats and
  Priism show them; the voxels stay as stored.
- Pictures: unsigned bytes and words as they are; other types as in the other scientific formats here
  (whole numbers 0-255/0-65535 as they are, else spread over 16 bits across the file, complex by
  magnitude) with `DV.` text entries for the type and range.
- The header and extended header are kept byte for byte; the writer sets only the size, type, `next`,
  `dvid`, counts, sequence and wave fields and writes the byte order it read (little-endian when new).
  A new file gets min, max and mean of each wavelength.
- Not supported: RCPNL (a different variant, Bio-Formats `RCPNLReader`), 4-bit pixels.

## Checked against

`Tests/.../Formats/DeltaVision/Fixtures`: files the mrc package wrote (`make_fixtures.py`, including a
1 KiB-rounded extended header) and a big-endian copy turned round field by field after the table above.
`expected.tsv` holds what mrc 0.4 reads (sizes, every section, the extended header) and whether Bio-Formats
9.0.0 gave the same plane for the last z, wavelength and time (it does for all but complex samples, which
it reads as floats). `toxo.dv` from the mrc tests (a real DeltaVision stack, 1.1 MB, not committed) is read
when `MEDICAL_CORPUS` points at a folder that has it.

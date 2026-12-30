# ECAT 7 — Siemens/CTI PET image (`.v`)

Issue #718. ECAT 7 image files: read and write. ECAT 6: not read.

## Provenance

- **Rung 1, converted:** nibabel `nibabel/ecat.py` (MIT): the main header (`main_header_dtd`) and image
  subheader (`subheader_dtd`) field layout, the data type and file type codes, the directory chain
  (`read_mlist`), and frames ordered by matrix number (`get_frame_order`). See `THIRD-PARTY-NOTICE.nibabel.txt`.
- The matrix number packing (`EncodeMatrix`) is the CTI matrix library's, which nibabel's test file confirms
  (`tinypet.v`: 0x01010006 is frame 6, plane 1, gate 1).
- VAX F-floating (data type 4) follows the VAX architecture: two little-endian 16-bit halves, high half
  first, exponent biased by 128, a hidden 0.1 bit. No sample file has it.
- **Oracle:** nibabel 5.5 (`nibabel.ecat.load`). `Tests/.../Ecat/Fixtures/expected.tsv` holds what it reads from
  the fixtures and from the files written here. nibabel reads every data type as big-endian, VAX types
  included; this reader reads VAX types little-endian, as the VAX stored them, so those types were not compared.
- ECAT 6 has no `MATRIX` magic and a different main header (VAX order). Its layout is only described in GPL
  code (TPCCLIB, XMedCon) and no sample file with a known licence was found, so it is not read.

## Layout

Blocks of 512 bytes, counted from 1. Block 1 is the main header, everything big-endian:

| Offset | Type | Field |
| --- | --- | --- |
| 0 | char[14] | magic, `MATRIX7…` (`MATRIX72v`, `MATRIX7011`) |
| 46 | u16 | software version (72, 73, 74) |
| 48 | u16 | system type |
| 50 | u16 | file type: 2 Image16, 6 Volume8, 7 Volume16, 10 Image8 are images; others (scans, normalisations) are refused |
| 66 | char[8] | isotope name |
| 74 | f32 | isotope half-life (s) |
| 144 | f32 | calibration factor |
| 166 | char[16] | patient id |
| 182 | char[32] | patient name |
| 330 | u16 | patient orientation (0–7, 8 unknown) |
| 352 | u16 | planes |
| 354 | u16 | frames |
| 356 | u16 | gates |

The directory starts in block 2: 32 rows of four s32. Row 0 is (free rows, next directory block, previous
directory block, rows used), free + used = 31; then a row per matrix: (matrix number, subheader block, last
block, status). The chain ends where the next block is 2 (or below). Each matrix: a 512-byte image subheader,
then the voxels from the next block, x fastest, then y, then z.

| Offset | Type | Subheader field |
| --- | --- | --- |
| 0 | u16 | data type: 1 byte (unsigned), 2 VAX i16, 3 VAX i32, 4 VAX f32, 5 IEEE f32, 6 Sun i16, 7 Sun i32 |
| 4, 6, 8 | u16 | x, y, z dimension |
| 10, 14, 18 | f32 | x, y, z offset (cm) |
| 26 | f32 | scale factor |
| 30, 32 | s16 | image min, max |
| 34, 38, 42 | f32 | x, y, z pixel size (cm) |
| 46 | u32 | frame duration (ms) |
| 50 | u32 | frame start time (ms) |
| 122 | char[40] | annotation |

Value = stored × scale factor × calibration factor.

## Writing

Main header (kept from the file read, with the fields above set), directory blocks of 31 rows chained as above,
then every frame: subheader (kept, with the fields above, min and max set) and voxels padded to a block. New files
are `MATRIX72v`, software version 72; bytes become a Volume8 file, other pictures Volume16 with Sun i16, Sun i32
or IEEE f32, whichever holds the numbers.

## Pictures

Every z-slice of every frame, frames in matrix-number order. `ScientificVolume/VolumeSamples` says how numbers
become grey; scaled numbers are spread over 16 bits, with `ECAT.Lowest`/`ECAT.Highest` to restore them.

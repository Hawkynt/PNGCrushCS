# Datum shift grids: NTv2 (`.gsb`), NOAA VDatum (`.gtx`), NADCON (`.los`, `.las`) and NADCON 5 (`.b`)

Issues #675, #672, #668 and #670. Read and write. What to add to a position or a height to get from one geodetic datum to another, at the
crossings (nodes) of a regular net of parallels and meridians.

## Sources

- **Rung 1:** GDAL `frmts/raw/ntv2dataset.cpp`, `gtxdataset.cpp`, `loslasdataset.cpp` and `noaabdataset.cpp` (MIT).
- [Esri, ntv2-file-routines](https://github.com/Esri/ntv2-file-routines) (Apache-2.0), for the meaning of the fields.
- [NOAA, VDatum transformation grid format](https://vdatum.noaa.gov/docs/gtx_info.html).
- [NOAA Technical Report NOS NGS 63](https://geodesy.noaa.gov/library/pdfs/NOAA_TR_NOS_NGS_0063.pdf), 10.2, for `.b`.
- NOAA's `geogrd.for` and `vertcon.for` (public domain), for the limits of NADCON grids and VERTCON's value without data.

## NTv2

Records of 16 bytes: a name of 8 characters, padded with blanks, and a value of 8 bytes. A value is a text of 8 characters, a double, or
an int32 with four zero bytes behind it. A file is little- or big-endian throughout; `NUM_OREC`, always 11, shows which.

```mermaid
flowchart LR
  A[overview, 11 records] --> B[sub-grid header, 11 records] --> C[nodes, 16 bytes each] --> D[more sub-grids] --> E[END record]
```

| Overview | Type | Meaning |
|---|---|---|
| `NUM_OREC`, `NUM_SREC` | int32 | records in the overview and in a sub-grid header, 11 each |
| `NUM_FILE` | int32 | number of sub-grids |
| `GS_TYPE` | text | unit of angles and shifts: `SECONDS`, `MINUTES` or `DEGREES` |
| `VERSION` | text | any |
| `SYSTEM_F`, `SYSTEM_T` | text | names of the datums; Canadian files call them `DATUM_F` and `DATUM_T` |
| `MAJOR_F`, `MINOR_F`, `MAJOR_T`, `MINOR_T` | double | axes of their ellipsoids in metres |

| Sub-grid header | Type | Meaning |
|---|---|---|
| `SUB_NAME`, `PARENT` | text | its name, and that of the coarser grid it refines or `NONE` |
| `CREATED`, `UPDATED` | text | dates in any form, may be blank |
| `S_LAT`, `N_LAT` | double | latitude of the lowest and highest row |
| `E_LONG`, `W_LONG` | double | longitude of the last and first column, **positive to the west** |
| `LAT_INC`, `LONG_INC` | double | distance between rows, between columns |
| `GS_COUNT` | int32 | number of nodes: rows times columns |

- Columns: (`W_LONG` - `E_LONG`) / `LONG_INC` + 1, rounded; rows alike.
- A node is four floats: shift of latitude, shift of longitude (positive to the west), accuracy of each in metres. Unknown
  accuracies are 0 or -1.
- The southernmost row comes first. Within a row, nodes run **from east to west**.
- The last record is `END` and a value without meaning.

## VDatum

Big-endian throughout:

| Offset | Type | Meaning |
|---|---|---|
| 0 | double | latitude of the lowest row, degrees |
| 8 | double | longitude of the first column, degrees, positive to the east, -180 to 180 or 0 to 360 |
| 16 | double | distance between rows |
| 24 | double | distance between columns |
| 32 | int32 | rows |
| 36 | int32 | columns |
| 40 | float[] | values, lowest row first, from west to east |

- Files from before October 2009 hold doubles instead of floats; only the size of the file tells.
- -88.8888 is a node without data. Values are metres, in grids made from VERTCON millimetres, in those from NADCON seconds of arc.

## NADCON

Little-endian, in records of 4 x (columns + 1) bytes. The header fills the first record:

| Offset | Type | Meaning |
|---|---|---|
| 0 | char[56] | title, padded with blanks |
| 56 | char[8] | program: `NADGRD`, `GEOGRD` or `vertc2.0` |
| 64 | int32 | columns |
| 68 | int32 | rows |
| 72 | int32 | grids, always 1 |
| 76 | float | longitude of the first column, degrees, positive to the east |
| 80 | float | distance between columns |
| 84 | float | latitude of the lowest row |
| 88 | float | distance between rows |
| 92 | float | angle, always 0 |
| 96 | | zeros or blanks up to the end of the record |

- Every further record is a row, lowest first: four zero bytes, then a float for each column from west to east.
- The header needs 96 bytes, so a grid has at least 23 columns.
- The program tells what the values are:

| Program | Extension | Values |
|---|---|---|
| `NADGRD` | `.las` | shift of latitude, seconds of arc |
| `NADGRD` | `.los` | shift of longitude, seconds of arc, **positive to the west** |
| `GEOGRD` | `.geo` | height of the geoid (GEOID90 to GEOID96), metres |
| `vertc2.0` | `.94` | NAVD 88 minus NGVD 29 (VERTCON 2), millimetres; 9999 is a node without data |

## NADCON 5, VERTCON 3 and GEOCON

FORTRAN records: each has its length in bytes as an int32 before and behind it. Either byte order; NADCON 5 is big-endian, VERTCON 3
little-endian.

| Offset | Type | Meaning |
|---|---|---|
| 0 | int32 | 44 |
| 4 | double | latitude of the lowest row, degrees |
| 12 | double | longitude of the first column, degrees, positive to the east, 0 to 360 |
| 20 | double | distance between rows |
| 28 | double | distance between columns |
| 36 | int32 | rows |
| 40 | int32 | columns |
| 44 | int32 | kind of the values |
| 48 | int32 | 44 |

- Every further record is a row, lowest first, from west to east.
- Kinds: 0 int32, 1 float, 2 int16, and -1 for heights in metres as int16: height = number / 10 + 3000.
- There is no value for a node without data.

## Reading here

- NTv2: a file whose `GS_COUNT` is not rows times columns is refused. What follows the last sub-grid is kept and written again.
- VDatum has no signature: a file is recognised by a header that describes a net on the globe. Wii U textures, also `.gtx`, open with
  `Gfx2`.
- VDatum files with fewer or more bytes than the header asks for are refused.
- NADCON: recognised by the program's name at offset 56. `.geo` is also GeoPaint's extension, `.las` that of laser scans.
- `.b` has no signature: recognised, and its byte order told, by a header that describes a net on the globe. The lengths around the
  records are not checked, as some writers leave them 0.
- `.los`, `.las`, `.geo`, `.94` and `.b` files with fewer or more bytes than the header asks for are refused, as are NADCON grids that state
  more than one grid.
- Not read: velocity grids (`.gvb`), which have NTv2's names in records of 24 bytes, and the text form of `.gtx` from before VDatum 3. No
  files of either were available.

## As a picture

- North is up, west is left.
- NTv2 has four pictures for each sub-grid, in the order of a node's numbers.
- Whole numbers from 0 to 255 are grey samples of 8 bits. Where all values are 1/257 of whole numbers and at most 255, they are samples of
  16 bits, so that 255 is white either way. Anything else is spread between the smallest and the largest value over 16 bits.
- Nodes without data are transparent.
- The fields of the headers travel as `NTv2.`, `VDatum.`, `NADCON.` and `NOAA.` text entries.

## Writing a picture

- Samples become values by the rule above. In NTv2 they are the shifts of latitude of a single grid, the other three numbers are 0.
- NTv2, NADCON (but for `vertc2.0`) and `.b` have no value for a node without data: transparency is dropped.
- NADCON: a picture narrower than 23 pixels is refused. The title is `NADCON EXTRACTED REGION` and the program `NADGRD`, unless text entries
  state others.
- `.b`: big-endian floats, unless text entries state another order or a kind that holds the samples.
- A picture without a place gets its lower left corner (VDatum, NADCON, `.b`) or its west edge and lowest row (NTv2) at 0 degrees, and 0.01 degrees
  between nodes, less where the net would pass the pole.

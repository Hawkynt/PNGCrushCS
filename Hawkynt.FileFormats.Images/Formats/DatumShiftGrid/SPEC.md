# Datum shift and geoid grids: NTv2 (`.gsb`), NOAA VDatum (`.gtx`), NADCON (`.los`, `.las`), NADCON 5 (`.b`), BYN (`.byn`) and ISG (`.isg`)

Issues #675, #672, #668, #670, #638 and #662. Read and write. What to add to a position or a height to get from one geodetic datum to another, at the
crossings (nodes) of a regular net of parallels and meridians.

## Sources

- **Rung 1:** GDAL `frmts/raw/ntv2dataset.cpp`, `gtxdataset.cpp`, `loslasdataset.cpp`, `noaabdataset.cpp` and `byndataset.cpp`, and
  `frmts/aaigrid/aaigriddataset.cpp` (MIT).
- [Esri, ntv2-file-routines](https://github.com/Esri/ntv2-file-routines) (Apache-2.0), for the meaning of the fields.
- [NOAA, VDatum transformation grid format](https://vdatum.noaa.gov/docs/gtx_info.html).
- [NOAA Technical Report NOS NGS 63](https://geodesy.noaa.gov/library/pdfs/NOAA_TR_NOS_NGS_0063.pdf), 10.2, for `.b`.
- NOAA's `geogrd.for` and `vertcon.for` (public domain), for the limits of NADCON grids and VERTCON's value without data.
- [NRCan, BYN Grid Format Description, 2023](https://webapp.csrs-scrs.nrcan-rncan.gc.ca/geod/tools-outils/sample_doc_files/NRCan_Geoid_GridFormat_EN_2023.pdf).
- ISG format [1.0](https://www.isgeoid.polimi.it/Geoid/ISG_format_v10_20160121.pdf),
  [1.01](https://www.isgeoid.polimi.it/Geoid/ISG_format_v101_20180915.pdf) and [2.0](https://www.isgeoid.polimi.it/Geoid/ISG_format_v20_20200625.pdf).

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

## BYN

Heights of the geoid by Natural Resources Canada; `.err` holds how uncertain they are. The header is little-endian, whatever the values are:

| Offset | Type | Meaning |
|---|---|---|
| 0, 4 | int32 | latitude of the lowest and the highest row, seconds of arc |
| 8, 12 | int32 | longitude of the first and the last column, positive to the east |
| 16, 18 | int16 | distance between rows, between columns |
| 20 | int16 | 1 for a grid of the globe |
| 22 | int16 | type: 0 undefined, 1 geoid, 2 and 3 deflections of the vertical, 4 gravity, 5 heights, 6 and 7 sea surface, 8 currents, 9 others |
| 24 | double | factor: stored number = value x factor |
| 32 | int16 | bytes of a number, 2 or 4 |
| 34 | int16 | height datum: 0 none, 1 CGVD28, 2 CGVD2013, 3 NAVD 88, 4 NAPGD2022 |
| 36, 38 | int16 | reference system in which the geoid is static, its version |
| 40 | int16 | 0 values, 1 their errors, 2 velocities, 3 their errors |
| 42 | int16 | sub-type, 0 to 9 |
| 44 | int16 | reference frame: 0 ITRF or WGS84, 1 NAD83(CSRS), 2 NATRF2022 |
| 46 | int16 | ellipsoid: GRS80, WGS84, ALT1, GRS67, ELLIP1, ALT2, ELLIP2, Clarke 1866 |
| 48 | int16 | byte order of the values: 0 big-endian, 1 little-endian |
| 50 | int16 | 1 where boundaries and distances are scaled by 1000 |
| 52, 60 | double | potential W0, constant GM |
| 68, 70 | int16 | tide system, version of the reference frame |
| 72 | float | epoch |
| 76 | int16 | 0 points, 1 means |
| 78 | int16 | 0 |
| 80 | | numbers, **highest row first**, from west to east |

- Rows: (north - south) / distance + 1; columns alike.
- No data: 32767 in two bytes, 9999 x factor in four.
- **Hypothesis:** scaled boundaries are thousands of seconds, as GDAL has it, or thousandths where they are too large for that. No such
  file was available.
- The fields from offset 52 on hold leftovers in some files.

## ISG

Text, in three parts:

```mermaid
flowchart LR
  A["comment (optional)"] --> B["begin_of_head ==="] --> C["keyword : text<br>keyword = number"] --> D["end_of_head ==="] --> E[values]
```

| Keyword | 1.0, 1.01 | 2.0 |
|---|---|---|
| `lat min`, `lat max`, `lon min`, `lon max` | edges of the outermost cells | outermost nodes |
| `delta lat`, `delta lon` | degrees | as `coord units` |
| `nrows`, `ncols`, `nodata`, `ISG format` | yes | yes |
| `model name`, `model type` | yes | yes |
| `units`, `reference` | yes | `data units`, `ref ellipsoid` |
| `model year`, `data type`, `ref frame`, `height datum`, `tide system`, `EPSG code`, `creation date` | | yes |
| `data format` | | `grid` or `sparse` |
| `data ordering` | | `N-to-S, W-to-E`, also written `N-S, W-E`; other orders of rows are allowed |
| `coord type`, `coord units`, `map projection` | | `geodetic` in `deg` or `dms`, or `projected` in `meters` or `feet` |
| `north min`, `east min`, `delta north` and so on | | instead of `lat` and `lon` where projected |

- `dms` is `-36°00'00"`; degrees and minutes may be missing: `30"`.
- `---` stands for what is unknown or does not apply.
- Values are `%10.4f` with blanks between them. Wide ones may touch: `-9999.0000-9999.0000`.
- Many files state distances rounded to four digits; boundaries and counts give the exact one.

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
- BYN has no signature: recognised by a header whose every field is in range and that lies on the globe. Files with fewer or more bytes
  than it asks for are refused.
- ISG: recognised by a line that starts with `begin_of_head` in the first 64 KiB. Values are counted, not lines. Where the stated distance fits
  only the other version's meaning of the boundaries, that one is taken. Grids in metres have no place in degrees.
- Not read: ISG files of scattered points. None was available, and the description's example of them lists its grid the other way up.
- Not read: velocity grids (`.gvb`), which have NTv2's names in records of 24 bytes, and the text form of `.gtx` from before VDatum 3. No
  files of either were available.

## As a picture

- North is up, west is left.
- NTv2 has four pictures for each sub-grid, in the order of a node's numbers.
- Whole numbers from 0 to 255 are grey samples of 8 bits. Where all values are 1/257 of whole numbers and at most 255, they are samples of
  16 bits, so that 255 is white either way. Anything else is spread between the smallest and the largest value over 16 bits.
- Nodes without data are transparent.
- The fields of the headers travel as `NTv2.`, `VDatum.`, `NADCON.`, `NOAA.` and `BYN.` text entries. For ISG, `ISG.Header` and `ISG.Comment` hold
  the whole texts.

## Writing a picture

- Samples become values by the rule above. In NTv2 they are the shifts of latitude of a single grid, the other three numbers are 0.
- NTv2, NADCON (but for `vertc2.0`) and `.b` have no value for a node without data: transparency is dropped.
- NADCON: a picture narrower than 23 pixels is refused. The title is `NADCON EXTRACTED REGION` and the program `NADGRD`, unless text entries
  state others.
- `.b`: big-endian floats, unless text entries state another order or a kind that holds the samples.
- BYN: little-endian numbers of four bytes with the factor 1, or 257 for samples of 16 bits, so that they equal the samples, unless text entries state a packing that holds
  the samples. Pictures too large for a net of whole seconds on the globe are refused.
- ISG: version 2.0, unless the header among the text entries fits the picture's size and values. Numbers with more than four decimals are written with
  as many as they need.
- A picture without a place gets its lower left corner (VDatum, NADCON, `.b`, BYN, ISG) or its west edge and lowest row (NTv2) at 0 degrees, and 0.01 degrees
  between nodes, less where the net would pass the pole.

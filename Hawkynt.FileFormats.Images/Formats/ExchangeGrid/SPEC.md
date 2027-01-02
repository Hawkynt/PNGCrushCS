# Exchange grids: GXF (`.gxf`), GRASS ASCII (`.asc`, `.txt`) and SIGDEM (`.sigdem`)

Issues #656, #654 and #687. Read and write. Heights or other measurements on a regular net.

## Sources

- **Rung 1:** GDAL `frmts/gxf`, `frmts/aaigrid` and `frmts/sigdem` (MIT).
- Geosoft: [GXF, revision 3.0, draft 9.1](https://pubs.usgs.gov/of/1999/of99-514/grids/gxf.pdf).
- GRASS GIS: [r.in.ascii](https://grass.osgeo.org/grass-stable/manuals/r.in.ascii.html) and
  [r.out.ascii](https://grass.osgeo.org/grass-stable/manuals/r.out.ascii.html).

## GXF

Text. A line that opens with `#` is a label; its data follow on the next lines. Lines that belong to no label are remarks. `#GRID`
comes last. Labels are told apart by their first four letters, in any case. Names that begin with `##` are the user's own.

| Label | Data | Without it |
|---|---|---|
| `#TITLE` | one line, with or without quotes | empty |
| `#POINTS`, `#ROWS` | points in a row, number of rows | required |
| `#PTSEPARATION`, `#RWSEPARATION` | distance of points in a row, of rows | 1 |
| `#XORIGIN`, `#YORIGIN` | place of the lower left point | 0 |
| `#ROTATION` | degrees, counter-clockwise | 0 |
| `#SENSE` | where the first point lies and where its row runs | 1 |
| `#TRANSFORM` | scale, offset, name of the unit: value = number * scale + offset | 1, 0 |
| `#DUMMY` | the number of a point without data | none |
| `#ZMINIMUM`, `#ZMAXIMUM` | range of the numbers before `#TRANSFORM` | unknown |
| `#UNIT_LENGTH` | name, metres | metres |
| `#MAP_PROJECTION` | name; datum, major axis, eccentricity, prime meridian; method and parameters | unknown |
| `#MAP_DATUM_TRANSFORM` | name and seven parameters to WGS 84 | none |
| `#GTYPE` | digits of a base-90 number, 0 for plain numbers | 0 |

- A line has at most 80 characters. Outside `#GRID`, a backslash at its end continues it on the next line.
- Fields are parted by blanks or a comma; names with blanks stand in quotes.

| `#SENSE` | First point | First row runs |
|---|---|---|
| 1, -1 | lower left | right, up |
| 2, -2 | upper left | down, right |
| 3, -3 | upper right | left, down |
| 4, -4 | lower right | up, left |

**Plain numbers** are parted by white space. A row starts on a new line and may take several.

**Base-90 numbers** have `#GTYPE` digits each, the highest first, characters 37 (`%`) to 126 (`~`), and nothing between them.

- `!` in every digit is a point without data.
- `"` in every digit opens a run: the next number is how often, the one after it what. A run may be broken between lines.
- Lines that open with `$` are remarks.

## GRASS ASCII

Text. Lines of a name, a colon and a value, then the numbers, highest row first, from west to east, parted by any white space.

| Name | Value | Without it |
|---|---|---|
| `north`, `south`, `east`, `west` | outer edges of the grid, as numbers or as degrees, `45:30:15.5N` | required |
| `rows`, `cols` | size | required |
| `null` | the word or number for no data | `*` |
| `type` | `int`, `float` or `double` | by the numbers |
| `multiplier` | value = number * multiplier | 1 |

Other names are skipped. 1.70141E+38 is no data too.

## SIGDEM

Big-endian. A header of 132 bytes, then an int32 for each cell: lowest row first, from west to east.

| Offset | Content |
|---|---|
| 0 | `SIGDEM` |
| 6 | int16 version, 1 or 2 with the same layout |
| 8 | int32 EPSG code; 0 where a `.prj` beside the file has the coordinate system |
| 12 | double[6] offset and scale of X, Y and Z |
| 60 | double[6] smallest X, Y, Z, largest X, Y, Z |
| 108 | int32 columns, int32 rows |
| 116 | double width, double height of a cell |

Value = offset of Z + number / scale of Z; with a scale of 0 it is the offset. The number -2147483648 stands for no data.

## Reading here

- GXF: a row that ends within a line is refused, as is a number with a digit below `%`. Up to 8 digits are read: more do not fit a double.
- GXF: a number is no data if it equals `#DUMMY` as text or as a number.
- GRASS: a number is no data if it equals `null` as text or as a number.
- SIGDEM: bytes behind the numbers are ignored.
- Refused: fewer numbers than stated, more on the last line of a GXF or behind a GRASS grid, other versions of SIGDEM.

Where GDAL differs:

- It does not apply `#TRANSFORM` to plain numbers, does not read grids whose rows run up or down, takes `$` lines for numbers, and
  takes any beginning of the `#DUMMY` text, such as `-1` for `-1e32`, for no data.
- Its base-90 numbers wrap around at 32 bits, which 5 digits exceed.
- It ignores `multiplier`, reads degrees up to the first colon and `*` as 0.
- It takes `#XORIGIN` and `#YORIGIN` for the first point; the description has them at the lower left whatever `#SENSE` says. They are
  kept as stated.

## As a picture

- North is up. Points without data are transparent.
- Whole values from 0 to 255 are grey samples of 8 bits, up to 65535 of 16 bits. Anything else is spread between the smallest and
  the largest value over 16 bits.
- Place, texts and the other objects of the header travel as `GXF.`, `GRASS.` and `SIGDEM.` text entries.

## Writing here

- Pictures become GXF with plain numbers; `FromValues` makes base-90 numbers that spread the values over all digits.
- GXF numbers that a beginning of `#DUMMY` equals get another decimal, for GDAL's sake.
- A 16-bit picture with no sample above 255 could be taken for an 8-bit one. GXF gets the remark `Grey samples of 16 bits`, GRASS the
  type `float`, SIGDEM a scale of 2; values of such grids are always shown with 16 bits.
- A SIGDEM grid without an EPSG code needs the `.prj` for GDAL to open it. Without a coordinate system it gets a nameless local one.

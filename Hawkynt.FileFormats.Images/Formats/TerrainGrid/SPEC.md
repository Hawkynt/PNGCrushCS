# Terrain grids: Binary Terrain (`.bt`) and ZMap Plus (`.zmap`, `.dat`)

Issues #700 and #701. Read and write. Heights or other measurements on a regular net.

## Sources

- **Rung 1:** GDAL `frmts/raw/btdataset.cpp` and `frmts/zmap/zmapdataset.cpp` (MIT).
- Ben Discoe, Virtual Terrain Project: [1.3](http://vterrain.org/Implementation/Formats/BT.html),
  [1.2](http://vterrain.org/Implementation/Formats/BT12.html), [1.1](http://vterrain.org/Implementation/Formats/BT11.html),
  [1.0](http://vterrain.org/Implementation/Formats/BT10.html).
- David M. Baker: [description of ZMap Plus](https://lists.osgeo.org/pipermail/gdal-dev/2011-June/029173.html).

## Binary Terrain

Little-endian. A header of 256 bytes, then the numbers: columns from west to east, each from south to north.

| Offset | 1.0 | 1.1 | 1.2 | 1.3 |
|---|---|---|---|---|
| 0 | `binterr1.0` | `binterr1.1` | `binterr1.2` | `binterr1.3` |
| 10 | int32 columns | same | same | same |
| 14 | int32 rows | same | same | same |
| 18 | int32 bytes a number | int16 bytes a number, int16 fractions | same | same |
| 22 | int16 UTM | int16 projection | same | int16 horizontal units |
| 24 | int16 UTM zone | same | same | same |
| 26 | float[4] boundaries | int16 datum | same | same |
| 28 | | double[4] boundaries | same | same |
| 42 | int16 fractions | | | |
| 60 | | | int16 external projection | same |
| 62 | | | | float metres in a unit of height |

- Boundaries: left, right, bottom, top.
- Numbers: 2 or 4 bytes signed, or 4 bytes single precision where the field "fractions" is not 0.
- -32768 is a point without data. A scale of 0 stands for 1.
- UTM zones of the southern hemisphere are negative.
- Horizontal units: 0 degrees, 1 metres, 2 international feet, 3 feet of the U.S. survey. Projection, before 1.3: 0 geographic, 1 UTM.
- Datum: an EPSG code from 6001, or a USGS code from -2 to 23.
- External projection 1: a `.prj` file of the same name holds the coordinate system as well-known text.

## ZMap Plus

Lines of text. `!` opens a remark. RMS also writes one behind the header that opens with `+`.

| Line | Fields, parted by commas |
|---|---|
| 1 | `@` and name, type `GRID`, values to a line |
| 2 | characters to a value, value without data, word without data, decimals, column of the first value |
| 3 | rows, columns, smallest X, largest X, smallest Y, largest Y |
| 4 | three zeros |
| 5 | `@` |

- A comma may also follow the last field of a line.
- The values come in columns from west to east, each from north to south. Most files start a new line for each column.
- Values are right-justified in their fields and may touch.
- A value without decimal point has its last digits as decimals, as many as line 2 states.
- The word without data counts where the value without data is missing.

## Boundaries

Both descriptions leave open whether boundaries are those of the outermost nodes or the outer edges of their cells. Files in use have
the nodes: the grids of the USGS state 1302000 m for 435 columns of 3000 m, a Binary Terrain grid of 20 m states 40960 m for 2049.
GDAL takes them for edges. They are kept as stated.

## Reading here

- Binary Terrain: bytes behind the numbers are ignored, unused bytes of the header are kept.
- ZMap Plus values are parted by blanks; where a run of characters is longer than a field, the width of the fields parts that line.
- A ZMap Plus value is no data if it equals the stated number before or after its decimals are applied.
- A value with an exponent and no decimal point is taken as it stands. **Hypothesis:** no description covers it.
- Refused: fewer values than stated, more in a text file, other versions, fractions of two bytes, the types of points and polygons.

**Not verified with a file in use:** Binary Terrain 1.0 and values without decimal point. GDAL takes the fractions of version 1.0 for
whole numbers, and multiplies values without decimal point instead of dividing them.

## As a picture

- North is up. Nodes without data are transparent.
- Whole numbers from 0 to 255 are grey samples of 8 bits, up to 65535 of 16 bits. Anything else is spread between the smallest and
  the largest value over 16 bits.
- Boundaries, codes, scale, name, remarks and `.prj` travel as `BT.` and `ZMap.` text entries.

## Writing here

- Samples of 8 bits become a Binary Terrain grid of 16-bit numbers, deeper ones one of 32-bit numbers. Such a grid is always shown
  with 16 bits where its numbers allow it.
- A 16-bit picture with no sample above 255 gets the remark `! Grey samples of 16 bits` in ZMap Plus: nothing else could tell it from
  an 8-bit one.
- ZMap Plus values have the stated decimals, or as many digits as it takes to read them back. Fields grow where a value needs it.

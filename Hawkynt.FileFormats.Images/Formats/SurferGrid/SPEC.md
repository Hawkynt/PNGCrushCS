# Golden Software Surfer grids (`.grd`)

Issues #651, #652 and #653. Read and write. Heights or other measurements at the crossings of a regular net of lines.

## Sources

- **Rung 1:** GDAL `frmts/gsg` (MIT).
- Golden Software: [Surfer 6 text grid](https://surferhelp.goldensoftware.com/topics/ascii_grid_file_format.htm),
  [Surfer 6 grid](https://grapherhelp.goldensoftware.com/subsys/surfer_6_grid_file_format.htm),
  [Surfer 7 grid](https://surferhelp.goldensoftware.com/topics/surfer_7_grid_file_format.htm).

## Common to all three

- Values lie on the crossings (nodes), so `xlo` and `xhi` are the middles of the outermost cells, not their edges.
- The lowest row (`ylo`) comes first. Within a row, values run from `xlo` to `xhi`.
- 1.70141e38 stands for a node without data. `zlo` and `zhi` leave such nodes out; both are 1.70141e38 where no node has data.
- Binary files are little-endian.

## Text, `DSAA`

Fields separated by any white space:

| Field | Meaning |
|---|---|
| `DSAA` | identification |
| `nx ny` | columns, rows |
| `xlo xhi` | range of X |
| `ylo yhi` | range of Y |
| `zlo zhi` | range of the values |
| values | `nx` times `ny` numbers |

Surfer and GDAL write ten values to a line with a blank after each, an empty line after each row, and lines ending in CR LF.

## Surfer 6, `DSBB`

| Offset | Type | Meaning |
|---|---|---|
| 0 | char[4] | `DSBB` |
| 4 | int16 | columns |
| 6 | int16 | rows |
| 8 | double[6] | `xlo xhi ylo yhi zlo zhi` |
| 56 | float[] | values |

A node without data is the single-precision number nearest to 1.70141e38, `EE FF FF 7E`.

## Surfer 7, `DSRB`

Sections, each opened by an int32 tag and an int32 size that does not count these eight bytes:

| Tag | Section |
|---|---|
| `DSRB` | int32 version, 1 or 2; always the first section |
| `GRID` | the 72 bytes below; a `DATA` section with the values follows at once |
| `DATA` | what the section before it describes |
| `FLTI` | int32 number of fault lines, int32 number of their points |

| Offset in `GRID` | Type | Meaning |
|---|---|---|
| 0 | int32 | rows |
| 4 | int32 | columns |
| 8 | double[2] | X and Y of the lower left node |
| 24 | double[2] | distance between columns, between rows |
| 40 | double[2] | `zlo zhi` |
| 56 | double | rotation, not used by Surfer |
| 64 | double | value of a node without data |

Values are doubles. In version 1 every value from the blank value up is no data, in version 2 only the blank value itself.

The `DATA` section of a fault section holds, for each line, int32 index of its first point and int32 number of points, and behind
them X and Y of every point as doubles. **Not verified:** no file with faults was available. The vendor's table can also be read as
if these lay in the `FLTI` section itself; both forms are read, the separate section is written.

## Reading here

- Text and `DSBB` files: every value from the blank value up is no data, as in version 1 of `DSRB`. GDAL only takes the exact value.
- Not-a-number is no data too.
- The first grid of a `DSRB` file is the picture. Sections that are not understood are kept and written again.
- Rotation is kept and not applied, as in GDAL.
- Refused: fewer values than stated, more values in a text file, sections that reach past the end, other versions.

## As a picture

- North is up. Nodes without data are transparent.
- Whole numbers from 0 to 255 are grey samples of 8 bits, up to 65535 of 16 bits. Anything else is spread between the smallest and
  the largest value over 16 bits.
- Position, spacing and rotation travel as `Surfer.` text entries.

## Writing here

- `zlo` and `zhi` are kept from a file that was read, otherwise counted.
- A 16-bit picture with no sample above 255 states 65535 as `zhi`: nothing else in these files could tell it from an 8-bit one.
- Text has the layout above, each number with as many digits as it takes to read it back.
- `DSBB` holds at most 32767 columns and rows.

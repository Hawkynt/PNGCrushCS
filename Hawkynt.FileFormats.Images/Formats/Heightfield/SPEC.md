# Heightfields: Terragen (`.ter`), Leveller (`.ter`) and HF2 (`.hf2`, `.hfz`)

Issues #690, #641 and #658. Read and write. Terrain as heights on a regular net, one value a point.

## Sources

- **Rung 1:** GDAL `frmts/terragen`, `frmts/leveller`, `frmts/hf2` (MIT); Planetside [tgter](https://github.com/mfairclough/tgter) (MIT);
  LibHFZ 1.4.3 (LGPL-2.1 or later).
- Planetside: [Terragen .TER format](https://docs.planetside.co.uk/wiki/Terragen_.TER_Format).
- Aaron Torpy: [HF2](http://www.bundysoft.com/docs/doku.php?id=l3dt:formats:specs:hf2) and its
  [extended header blocks](http://www.bundysoft.com/docs/doku.php?id=l3dt:formats:specs:hf2:extheaderblocks).
- No description of Leveller was found; GDAL's driver is by its maker, Daylon Graphics.

All three are little-endian. The first bytes tell them apart: `TERRAGENTERRAIN `, `trrn` and a version, `HF2` and a null.

## Terragen

16 bytes of identification, then chunks: four letters and their data, aligned to four bytes. Chunks state no length.

| Chunk | Data | Default |
|---|---|---|
| `SIZE` | uint16 points on the shorter side less 1, 2 bytes padding | required |
| `XPTS`, `YPTS` | uint16 points from west to east, from south to north, 2 bytes padding each | a square |
| `SCAL` | float[3] metres in a terrain unit: x, y, z | 30 |
| `CRAD` | float radius of the planet in kilometres | 6370 |
| `CRVM` | uint32: 0 flat, 1 draped over the planet | 0 |
| `ALTW` | int16 height scale, int16 base height, int16 elevations | required |
| `EOF ` | none, the end | |

- Elevations run from west to east, southern row first. `ALTW` comes behind all others but `EOF `.
- Height in terrain units = base height + elevation × height scale / 65536. Times `SCAL` z: metres.

## Leveller

`trrn`, a byte with the version (4 to 12), then tags: a byte with the length of the name (1 to 64), the name, uint32 length of the
data, the data. Any order; a name not known is passed over.

| Tag | Data |
|---|---|
| `hf_w`, `hf_b` | int32 columns, rows |
| `hf_data` | the heights, northern row first: float, before version 6 int32 in 1/65536 |
| `hf_worldspacing` | double distance of two points and factor of the heights, before version 7 |
| `hf_worldspacinglabel` | text, unit of both: short name, blank, long name, before version 7 |
| `csclass` | int32 coordinate system: 0 none, 1 local, 2 on the earth; this and all below from version 7 on |
| `coordsys_wkt` | text, the coordinate system as well-known text |
| `coordsys_units` | int32 unit of a local system |
| `coordsys_haselevm` | int32, not 0 if the three following count |
| `coordsys_em_scale`, `coordsys_em_base` | double factor of the heights, and what is then added |
| `coordsys_em_units` | int32 unit of the heights |
| `coordsys_da0_…`, `coordsys_da1_…` | axis from north to south, from west to east: int32 `style`, int32 `fixedend`, double `v0`, double `v1` |

- A text is two tags: the name with `l` holds its length as int32, the name with `d` its bytes.
- A unit is its short name as letters from the highest byte on: `m` is 0x6D000000, `sft` 0x73667400.
- Styles of an axis: 0 `v0` and `v1` are its ends; 1 one is an end, the other the length; 2 one is an end, the other the distance
  of two points. `fixedend` says which one is the end: 0 `v0`, 1 `v1`.
- Before version 7 the origin lies in the middle of the heightfield.

## HF2

| Offset | Data |
|---|---|
| 0 | `HF2` and a null |
| 4 | uint16 version, 0 |
| 6, 10 | uint32 columns, rows |
| 14 | uint16 points along a tile, from 8 |
| 16 | float vertical precision in metres |
| 20 | float metres between two points |
| 24 | uint32 length of the extended header |
| 28 | extended header, then the tiles |

- A block of the extended header: type (4 bytes: `txt`, `xml`, `bin`), name (16 bytes), uint32 length, data.

| Block | Data |
|---|---|
| `georef-extents` | int16 unit (0 degrees, 1 metres, 2 imperial feet, 3 U.S. survey feet), double left, right, bottom, top |
| `georef-utm`, `georef-datum`, `georef-epsg-prj` | int16 code |
| `precis-rel` | float vertical precision relative to the distance of two points |
| `app-name` | text, the program |

- Tiles run from west to east, southern row of tiles first. Those at the eastern and northern edge are cut off.
- A tile: float scale, float offset, then its rows from south to north.
- A row: byte size of the differences (1, 2 or 4), int32 first step, then the signed difference from each point to the next.
- Height in metres = step × scale + offset.
- `.hfz` and `.hf2.gz` are the same under gzip.

The author's page gives the range of differences of 2 bytes as -65536 to 65535. They are int16, in his library too.

## Reading here

- Terragen: a chunk that is not known is passed over four bytes at a time. What follows the elevations is ignored.
- Leveller: every tag is kept, also by the writer. Where a name comes twice, the first counts.
- Refused: fewer heights than stated, other versions, sizes of 0, HF2 differences that leave the range of 32 bits, HF2 blocks that
  reach beyond the extended header, HF2 tiles of fewer than 8 points.

## As a picture

- North is up. Heights that are whole numbers from 0 to 255 (in Terragen: quarters of a terrain unit) are grey samples of 8 bits,
  up to 65535 of 16 bits. Anything else is spread between the lowest and the highest over 16 bits.
- Leveller shows its heights before scale and base. Those that are no number are transparent.
- Scales, places, units and texts travel as `Terragen.`, `Leveller.` and `HF2.` text entries.

## Writing here

- None of the three knows a point without data: transparent pixels become height 0.
- Terragen: every chunk, a height scale of 16384 and 4 metres in a terrain unit, which makes a sample one metre high. Samples of 8 bits
  are stored as they are, those of 16 bits less 32768 over a base height of 8192.
- Leveller: version 7, samples as heights. HF2: tiles of 256, scale 1, offset 0, each row in the smallest differences that hold it.
- A 16-bit picture with no sample above 255 gets the tag `sample_bits` or the block `sample-bits` with 16: nothing else could tell
  it from an 8-bit one.
- Heights in metres become an HF2 heightfield through `Hf2File.FromHeights`, off by half a step at most.

**Not verified with a file in use:** every version of Leveller but 6. GDAL reads what is written here in versions 4 to 12. Its own
writer states 8 bytes for the 4 of `hf_w` and `hf_b`, so that neither it nor this reader opens its files. GDAL refuses Leveller
heightfields with fewer than two rows or columns; they are written here if a picture is that small.

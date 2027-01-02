# Tile sets: MBTiles (`.mbtiles`) and GeoPackage (`.gpkg`)

Issues #1064 and #1060. Read and write. Maps cut into small pictures, in several sizes, inside an SQLite 3 database.

## Sources

- **Rung 1:** GDAL `frmts/mbtiles` and `ogr/ogrsf_frmts/gpkg` (MIT).
- [MBTiles 1.3](https://github.com/mapbox/mbtiles-spec/blob/master/1.3/spec.md).
- [OGC GeoPackage Encoding Standard](https://www.geopackage.org/spec/) and its
  [Tiled Gridded Coverage Data extension](https://docs.ogc.org/is/17-066r2/17-066r2.html).
- [SQLite database file format](https://www.sqlite.org/fileformat2.html).

```mermaid
flowchart LR
  db[SQLite database] --> set[tile table] --> level[zoom level] --> tile[PNG, JPEG, WebP or TIFF]
  bounds[stated bounds] --> level
  level --> picture[one picture a level, finest first]
```

## Database

- Tables and tables `WITHOUT ROWID` are read; indexes and journals are not.
- `tiles` may be a view, which most MBTiles of older tools have. A view is read where it selects columns, `rowid` or whole-number
  sums of them from one table, or from two joined by one equal column. Other views are refused.

## MBTiles

| Table | Columns |
|---|---|
| `metadata` | `name`, `value` |
| `tiles` | `zoom_level`, `tile_column`, `tile_row`, `tile_data` |

- Level *z* covers the world in spherical Mercator with 2^*z* by 2^*z* tiles, *z* from 0 to 30. `tile_row` 0 is the **lowest** row.
- All tiles are square and of one size, mostly 256; the first tile of the finest level tells.
- `bounds` is west, south, east, north in degrees. It is left aside where it is no area or reaches 89.99 degrees north or south.
- Edge of the world: 20037508.342789244 on a sphere of radius 6378137.
- Tiles that are no pictures, `pbf` above all, are vector data and refused.
- No number of its own marks the file, only the names of the tables. Where those lie behind the first page, the extension tells.

## GeoPackage

The number at byte 68 of the database is `GPKG`, `GP10` or `GP11`.

| Table | Use |
|---|---|
| `gpkg_contents` | names every table; `data_type` is `tiles` or `2d-gridded-coverage` for the ones read here |
| `gpkg_tile_matrix_set` | bounds of all tiles, in the units of the coordinate system |
| `gpkg_tile_matrix` | for each level: number and size of tiles, size of a pixel |
| the tile table | `id`, `zoom_level`, `tile_column`, `tile_row`, `tile_data`; row 0 is the **highest** |
| `gpkg_spatial_ref_sys` | coordinate systems |
| `gpkg_2d_gridded_coverage_ancillary` | `datatype`, `scale`, `offset`, `data_null` of a coverage |
| `gpkg_2d_gridded_tile_ancillary` | `scale` and `offset` of one tile of it |

- Coverage of `integer`: PNG tiles of 16-bit grey. value = (sample * tile scale + tile offset) * scale + offset.
- Coverage of `float`: TIFF tiles of one 32-bit floating-point channel, which are the values.
- `data_null` is the stored sample of a place without data.
- `gpkg_contents` may state narrower bounds. They count only if its coordinate system is that of the tiles.

## Pictures

- One picture for each level, the finest first, table after table. It covers the stated bounds, rounded to pixels, or all
  tiles if none are stated. Places without a tile are transparent.
- Left edge = floor(0.5 + distance / pixel size), width = floor(0.5 + extent / pixel size); the same downwards.
- Many files state the whole world for a few tiles. Where the bounds have more than 2^28 pixels, or more than 2^24 and 64 times
  the area of the tiles, they are cut to the tiles there are. A level that is still too large gives no picture. Parts of it can
  be drawn.
- Tiles draw in RGBA with 8 bits. Coverages draw in 16-bit grey, with alpha where a tile is missing or `data_null` is set:
  their samples if nothing is scaled, else the values spread between the smallest and the largest.
- A tile that cannot be read, or has another size than its level, is an error.

## Writing

- A file that was read is written as it was.
- The same picture gives the same bytes on the same runtime; `last_change` is always 2000-01-01.
- A picture becomes one level of 256 by 256 tiles. Tiles the picture fills are opaque if it is there; the rest is transparent.
- MBTiles: the lowest level with room for the picture, in the middle of the world, unless the picture's text entries
  (`MBTiles.zoom`, `.left`, `.top`, `.tilesize`) still say where it came from. Pictures have no zoom levels below.
- GeoPackage: version 1.2, pixels of size 1 in the undefined Cartesian system -1, unless the text entries say otherwise.
- GeoPackage: 16-bit grey becomes an `integer` coverage. Transparent pixels take a sample the picture does not use as
  `data_null`. Where there is none, or alpha is partial, 8-bit tiles are written.
- PNG is the default. JPEG and WebP tiles are written on demand; the latter register the extension `gpkg_webp`.

## Where GDAL differs

- GDAL shows the whole stated bounds of any size, and counts bounds of another coordinate system as if
  they were in that of the tiles.
- GDAL leaves a tile it cannot read empty.
- GDAL rounds the values of a scaled `integer` coverage to whole numbers where `precision` is 1.

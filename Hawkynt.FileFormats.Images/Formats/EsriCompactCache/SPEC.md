# Esri Compact Cache (`.tpkx`, `.tpk`, `.bundle`, `.bundlx`, `conf.xml`)

Issue #1058. Read and write. Maps of ArcGIS cut into small pictures, up to 128 by 128 of them in one file.

## Sources

- **Rung 1:** GDAL `frmts/esric` (MIT), storage version 2.
- [Compact Cache V2](https://github.com/Esri/raster-tiles-compactcache/blob/master/CompactCacheV2.md) and
  [Tile Package Specification](https://github.com/Esri/tile-package-spec), both by Esri.
- Storage version 1 has no description by Esri. Its layout is that of
  [tiler-arcgis-bundle](https://github.com/fuzhenn/tiler-arcgis-bundle) (MIT) and of every bundle found in use.

```mermaid
flowchart LR
  package[".tpkx, .tpk (ZIP)"] --> scheme
  folder[folder of a cache] --> scheme["root.json or conf.xml"]
  scheme --> level["level: folder L00, L01 ..."] --> bundle["bundle: R0000C0000"] --> tile[PNG or JPEG]
  single[one bundle alone] --> tile
```

## Files

| Part | In a `.tpkx` | In a `.tpk` or a folder |
|---|---|---|
| tiling scheme | `root.json` | `conf.xml` |
| extent of the map | `fullExtent` in it | `conf.cdi` beside it |
| bundles | `tileBundlesPath`, mostly `tile` | `_alllayers` beside it |

- Level folders are `L` and the level in two or more decimal digits. Level 0 is the coarsest.
- Bundles are `R` and the first row, `C` and the first column, in four or more hexadecimal digits. Both are multiples of 128.
- Exploded caches have `L00/R00000000/C00000000.png` (or `.jpg`) instead, one file a tile, numbers in hexadecimal.
- Row 0 is the **highest**, column 0 the leftmost. `TileOrigin` is the upper left corner of the grid.

## Scheme

| `conf.xml` | `root.json` | |
|---|---|---|
| `TileCacheInfo/TileCols`, `TileRows` | `tileInfo/cols`, `rows` | size of a tile |
| `TileCacheInfo/TileOrigin/X`, `Y` | `tileInfo/origin/x`, `y` | corner of the grid |
| `LODInfo/LevelID`, `Resolution`, `Scale` | `lods[]/level`, `resolution`, `scale` | levels; resolution is the size of a pixel |
| `SpatialReference/WKID`, `LatestWKID`, `WKT` | `spatialReference/wkid`, `latestWkid`, `wkt` | coordinate system |
| `CacheStorageInfo/StorageFormat` | `storageInfo/storageFormat` | `esriMapCacheStorageModeCompact`, `…CompactV2` or `…Exploded` |
| `CacheStorageInfo/PacketSize` | `storageInfo/packetSize` | always 128 in bundles |
| `TileImageInfo/CacheTileFormat` | `tileImageInfo/format` | `PNG`, `PNG8`, `PNG24`, `PNG32`, `JPEG`, `MIXED` |

What a bundle holds is taken from the bundle, not from the stated storage format.

## Bundle, version 2

Little-endian. 64 bytes of header, 16384 index entries of 8 bytes, tiles.

| Offset | Size | Value |
|---|---|---|
| 0 | 4 | 3 |
| 4 | 4 | 16384; 0 in some |
| 8 | 4 | size of the largest tile |
| 12 | 4 | 5 |
| 16 | 8 | unused bytes, 0 |
| 24 | 8 | size of the file |
| 32 | 8 | 40 |
| 40 | 4 | 131092 |
| 44 | 16 | 3, 16, 16384, 5 |
| 60 | 4 | 131072 |

- Entry of a tile: 128 * row + column. Bits 0 to 39 are the offset, bits 40 to 63 the size. Size 0 is no tile.
- The size stands once more in the 4 bytes before a tile.
- The two coarsest levels of Esri's sample `Usa.tpkx` have the size written over the first 4 bytes of their PNG tiles. Where
  the data begins with the fifth byte of a PNG file, those 4 bytes are put back, and the last 4 belong to no tile.

## Bundle, version 1

Two files. The `.bundle` has 60 bytes of header and the tiles, each behind its size in 4 bytes. Every place has such a size; 0 is
no tile.

| Offset | Size | Value |
|---|---|---|
| 0 | 4 | 3 |
| 4 | 4 | 16384 |
| 8 | 4 | size of the largest tile |
| 12 | 4 | 5 |
| 16 | 8 | 4 times the number of tiles; 0 in packages |
| 24 | 8 | size of the file |
| 32 | 8 | 40 |
| 40 | 4 | 16 |
| 44 | 16 | first row, last row, first column, last column |

The `.bundlx` has 16 bytes (3, 16, 16384, 5), 16384 offsets of 5 bytes, and 16 bytes (0, 16, 16, 0).

- Entry of a tile: 128 * **column** + row, the other way round than in version 2. The offset is that of the size.
- Caches in folders have the 16384 sizes of 0 first and the tiles behind them. Packages have them in the order of the index, with
  the tiles in between. So only the size at an offset tells whether there is a tile.

## Pictures

- One picture for each level, the finest first. It covers the stated extent if that is in the coordinate system of the tiles,
  else all tiles. Left edge = floor(distance / resolution + 0.001), right edge = ceil(distance / resolution - 0.001); the same
  downwards. An extent mostly without tiles is cut to them, as `../TileSet/SPEC.md` says.
- A level whose tiles span more than 2^28 pixels is left out.
- A bundle opened alone is one picture of its tiles, or several blocks of them if that is more than 2^28 pixels.
- A `.bundle` of version 1 needs its `.bundlx` beside it.
- Tiles are drawn in RGBA. Places without a tile are transparent.
- Refused: vector tiles, LERC tiles (elevation), sizes of a tile other than the stated one.

## Writing

- A package or bundle of version 2 that was read is written as it was. Any other cache is put into a `.tpkx`, its tiles unchanged.
- A picture becomes a `.tpkx` of one level, in tiles of 256 by 256: the lowest level of the usual Web Mercator scheme (102100)
  with room for it, in the middle of the world. The picture's text entries (`EsriCompactCache.level`, `.left`, `.top`,
  `.resolution`, `.originx`, ...) lead it back to where it came from.
- `fullExtent` is the picture, so its size comes back. `minLOD` and `maxLOD` are its level. There is no thumbnail.
- Parts are stored, not packed, as Esri's are. The same picture gives the same bytes on the same runtime.
- PNG is the default; JPEG on demand, for tiles without transparency.

## Where GDAL differs

- GDAL reads storage version 2 only, and no single bundles.
- GDAL shows the whole grid of a `conf.xml`, which it takes as symmetric around 0, and no `conf.cdi`.
- GDAL has no transparency where the stated format is JPEG, and ignores the transparent shade of grey PNG tiles.
- GDAL leaves the bundles of a `conf.xml` empty that state 0 tiles at offset 4, and fails at the damaged tiles named above.

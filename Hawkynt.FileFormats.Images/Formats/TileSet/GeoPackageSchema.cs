using System.Collections.Generic;
using System.Linq;
using FileFormat.Sqlite;

namespace FileFormat.TileSet;

/// <summary>The tables every GeoPackage has, those of its tiles, and the rows that are the same in all of them.</summary>
/// <remarks>The statements and definitions are those of the standard, as GDAL writes them.</remarks>
internal static class GeoPackageSchema {

  public const string CoverageAncillary = "gpkg_2d_gridded_coverage_ancillary";
  public const string TileAncillary = "gpkg_2d_gridded_tile_ancillary";

  private const string _CoverageExtension = "gpkg_2d_gridded_coverage";
  private const string _CoverageStandard = "http://docs.opengeospatial.org/is/17-066r1/17-066r1.html";
  private const string _WebPStandard = "http://www.geopackage.org/spec120/#extension_tiles_webp";

  private const string _Wgs84 = """
    GEOGCS["WGS 84",DATUM["WGS_1984",SPHEROID["WGS 84",6378137,298.257223563,AUTHORITY["EPSG","7030"]],AUTHORITY["EPSG","6326"]],PRIMEM["Greenwich",0,AUTHORITY["EPSG","8901"]],UNIT["degree",0.0174532925199433,AUTHORITY["EPSG","9122"]],AXIS["Latitude",NORTH],AXIS["Longitude",EAST],AUTHORITY["EPSG","4326"]]
    """;

  private const string _Wgs84Newer = """
    GEODCRS["WGS 84", DATUM["World Geodetic System 1984", ELLIPSOID["WGS 84",6378137, 298.257223563, LENGTHUNIT["metre", 1.0]]], PRIMEM["Greenwich", 0.0, ANGLEUNIT["degree",0.0174532925199433]], CS[ellipsoidal, 2], AXIS["latitude", north, ORDER[1]], AXIS["longitude", east, ORDER[2]], ANGLEUNIT["degree", 0.0174532925199433], ID["EPSG", 4326]]
    """;

  private const string _Wgs84WithHeight = """
    GEODCRS["WGS 84",DATUM["World Geodetic System 1984",  ELLIPSOID["WGS 84",6378137,298.257223563,LENGTHUNIT["metre",1.0]]],CS[ellipsoidal,3],  AXIS["latitude",north,ORDER[1],ANGLEUNIT["degree",0.0174532925199433]],  AXIS["longitude",east,ORDER[2],ANGLEUNIT["degree",0.0174532925199433]],  AXIS["ellipsoidal height",up,ORDER[3],LENGTHUNIT["metre",1.0]],ID["EPSG",4979]]
    """;

  /// <summary>Adds the tables, which have no rows yet.</summary>
  /// <param name="writer">The database.</param>
  /// <param name="table">The name of the table of tiles.</param>
  /// <param name="isCoverage">Whether the tiles hold measurements.</param>
  /// <param name="isExtended">Whether anything beyond the core of the standard is used.</param>
  public static void AddTables(SqliteWriter writer, string table, bool isCoverage, bool isExtended) {
    writer.AddTable("CREATE TABLE gpkg_spatial_ref_sys (srs_name TEXT NOT NULL,srs_id INTEGER NOT NULL PRIMARY KEY,organization TEXT NOT NULL,organization_coordsys_id INTEGER NOT NULL,definition  TEXT NOT NULL,description TEXT"
      + (isCoverage ? ", definition_12_063 TEXT NOT NULL)" : ")"));
    writer.AddTable("CREATE TABLE gpkg_contents (table_name TEXT NOT NULL PRIMARY KEY,data_type TEXT NOT NULL,identifier TEXT UNIQUE,description TEXT DEFAULT '',last_change DATETIME NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),min_x DOUBLE, min_y DOUBLE,max_x DOUBLE, max_y DOUBLE,srs_id INTEGER,CONSTRAINT fk_gc_r_srs_id FOREIGN KEY (srs_id) REFERENCES gpkg_spatial_ref_sys(srs_id))");
    writer.AddTable("CREATE TABLE gpkg_tile_matrix_set (table_name TEXT NOT NULL PRIMARY KEY,srs_id INTEGER NOT NULL,min_x DOUBLE NOT NULL,min_y DOUBLE NOT NULL,max_x DOUBLE NOT NULL,max_y DOUBLE NOT NULL,CONSTRAINT fk_gtms_table_name FOREIGN KEY (table_name) REFERENCES gpkg_contents(table_name),CONSTRAINT fk_gtms_srs FOREIGN KEY (srs_id) REFERENCES gpkg_spatial_ref_sys (srs_id))");
    writer.AddTable("CREATE TABLE gpkg_tile_matrix (table_name TEXT NOT NULL,zoom_level INTEGER NOT NULL,matrix_width INTEGER NOT NULL,matrix_height INTEGER NOT NULL,tile_width INTEGER NOT NULL,tile_height INTEGER NOT NULL,pixel_x_size DOUBLE NOT NULL,pixel_y_size DOUBLE NOT NULL,CONSTRAINT pk_ttm PRIMARY KEY (table_name, zoom_level),CONSTRAINT fk_tmm_table_name FOREIGN KEY (table_name) REFERENCES gpkg_contents(table_name))");
    if (isExtended)
      writer.AddTable("CREATE TABLE gpkg_extensions (table_name TEXT,column_name TEXT,extension_name TEXT NOT NULL,definition TEXT NOT NULL,scope TEXT NOT NULL,CONSTRAINT ge_tce UNIQUE (table_name, column_name, extension_name))");
    if (isCoverage) {
      writer.AddTable($"CREATE TABLE {CoverageAncillary} (id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,tile_matrix_set_name TEXT NOT NULL UNIQUE,datatype TEXT NOT NULL DEFAULT 'integer',scale REAL NOT NULL DEFAULT 1.0,offset REAL NOT NULL DEFAULT 0.0,precision REAL DEFAULT 1.0,data_null REAL,grid_cell_encoding TEXT DEFAULT 'grid-value-is-center',uom TEXT,field_name TEXT DEFAULT 'Height',quantity_definition TEXT DEFAULT 'Height',CONSTRAINT fk_g2dgtct_name FOREIGN KEY(tile_matrix_set_name) REFERENCES gpkg_tile_matrix_set ( table_name ) CHECK (datatype in ('integer','float')))");
      writer.AddTable($"CREATE TABLE {TileAncillary} (id INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,tpudt_name TEXT NOT NULL,tpudt_id INTEGER NOT NULL,scale REAL NOT NULL DEFAULT 1.0,offset REAL NOT NULL DEFAULT 0.0,min REAL DEFAULT NULL,max REAL DEFAULT NULL,mean REAL DEFAULT NULL,std_dev REAL DEFAULT NULL,CONSTRAINT fk_g2dgtat_name FOREIGN KEY (tpudt_name) REFERENCES gpkg_contents(table_name),UNIQUE (tpudt_name, tpudt_id))");
    }

    writer.AddTable($"CREATE TABLE \"{table.Replace("\"", "\"\"")}\" (id INTEGER PRIMARY KEY AUTOINCREMENT,zoom_level INTEGER NOT NULL,tile_column INTEGER NOT NULL,tile_row INTEGER NOT NULL,tile_data BLOB NOT NULL,UNIQUE (zoom_level, tile_column, tile_row))");
  }

  /// <summary>Adds the coordinate systems that have to be there, and the one of the tiles.</summary>
  public static void AddReferenceSystems(SqliteWriter writer, TileReferenceSystem used, bool isCoverage) {
    List<(TileReferenceSystem System, string Description, string Newer)> systems = [
      (TileReferenceSystem.Undefined, "undefined Cartesian coordinate reference system", "undefined"),
      (new(0, "Undefined geographic SRS", "NONE", 0, "undefined"), "undefined geographic coordinate reference system", "undefined"),
      (new(4326, "WGS 84 geodetic", "EPSG", 4326, _Wgs84), "longitude/latitude coordinates in decimal degrees on the WGS 84 spheroid", _Wgs84Newer),
    ];
    if (isCoverage)
      systems.Add((new(4979, "WGS 84 3D", "EPSG", 4979, "undefined"), "", _Wgs84WithHeight));
    if (systems.All(s => s.System.Id != used.Id))
      systems.Add((used, "", "undefined"));

    foreach (var (system, description, newer) in systems.OrderBy(static s => s.System.Id)) {
      List<(string, object?)> values = [
        ("srs_name", system.Name), ("organization", system.Organization), ("organization_coordsys_id", (long)system.Code), ("definition", system.Definition),
        ("description", description.Length > 0 ? description : null),
      ];
      if (isCoverage)
        values.Add(("definition_12_063", newer));
      writer.AddRow("gpkg_spatial_ref_sys", system.Id, [.. values]);
    }
  }

  /// <summary>Names what is used beyond the core of the standard.</summary>
  public static void AddExtensions(SqliteWriter writer, string table, bool isCoverage) {
    void Add(string of, string? column, string name, string definition)
      => writer.AddRow("gpkg_extensions", ("table_name", of), ("column_name", column), ("extension_name", name), ("definition", definition), ("scope", "read-write"));

    if (!isCoverage) {
      Add(table, "tile_data", "gpkg_webp", _WebPStandard);
      return;
    }

    Add(CoverageAncillary, null, _CoverageExtension, _CoverageStandard);
    Add(TileAncillary, null, _CoverageExtension, _CoverageStandard);
    Add(table, "tile_data", _CoverageExtension, _CoverageStandard);
  }
}

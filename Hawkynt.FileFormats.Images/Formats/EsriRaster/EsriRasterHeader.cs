using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.EsriRaster;

/// <summary>The <c>.hdr</c> file of an Esri raster: one keyword and its value a line, in any order and any case.</summary>
/// <remarks>
/// Lines that do not open with a keyword are comments, and so is what follows a value. The text is kept as it
/// was read, so that comments and the entries of other programs outlive a rewrite.
/// </remarks>
public sealed class EsriRasterHeader {

  /// <summary>The largest header read; real ones take a few hundred bytes.</summary>
  internal const int LargestSize = 1 << 16;

  private const int _LARGEST_BAND_COUNT = ushort.MaxValue;

  /// <summary>Keywords no other text format handled here opens with.</summary>
  private static readonly HashSet<string> _telling = new(StringComparer.OrdinalIgnoreCase) {
    "BYTEORDER", "LAYOUT", "NBANDS", "NBITS", "BANDROWBYTES", "TOTALROWBYTES", "BANDGAPBYTES", "SKIPBYTES", "PIXELTYPE", "ULXMAP", "ULYMAP", "XDIM", "YDIM",
  };

  private EsriRasterHeader(string text) => this.Text = text;

  /// <summary>The text of the file.</summary>
  public string Text { get; }

  /// <summary>How many columns the raster has (<c>NCOLS</c>).</summary>
  public int Columns { get; private set; }

  /// <summary>How many rows the raster has (<c>NROWS</c>).</summary>
  public int Rows { get; private set; }

  /// <summary>How many bands the raster has (<c>NBANDS</c>).</summary>
  public int Bands { get; private set; } = 1;

  /// <summary>How many bits a sample takes (<c>NBITS</c>), or <c>null</c> where the header leaves that to the size of the data.</summary>
  public int? BitsPerSample { get; private set; }

  /// <summary>What the samples are (<c>PIXELTYPE</c>), or <c>null</c> where the header does not say.</summary>
  public EsriRasterSampleType? SampleType { get; private set; }

  /// <summary>Whether the low byte of a sample comes first (<c>BYTEORDER I</c> or <c>LSBFIRST</c>).</summary>
  /// <remarks>Esri has a silent header mean the byte order of the machine reading it. GDAL takes it for the high byte first, and so does this.</remarks>
  public bool IsLittleEndian { get; private set; }

  /// <summary>How the bands lie in the data (<c>LAYOUT</c>).</summary>
  public EsriRasterLayout Layout { get; private set; }

  /// <summary>How many bytes of the data file come before the samples (<c>SKIPBYTES</c>).</summary>
  public long SkipBytes { get; private set; }

  /// <summary>How many bytes a row of one band takes (<c>BANDROWBYTES</c>), or <c>null</c> for no more than it needs.</summary>
  public long? BandRowBytes { get; private set; }

  /// <summary>How many bytes a row takes (<c>TOTALROWBYTES</c>), or <c>null</c> for no more than it needs.</summary>
  public long? TotalRowBytes { get; private set; }

  /// <summary>How many bytes lie between the bands of a band-sequential file (<c>BANDGAPBYTES</c>).</summary>
  public long BandGapBytes { get; private set; }

  /// <summary>The value that stands for no data (<c>NODATA</c>, <c>NODATA_value</c>), or <c>null</c> where the header names none.</summary>
  public double? NoData { get; private set; }

  /// <summary>Where the raster lies as GDAL's six terms, or <c>null</c> where the header does not say.</summary>
  /// <remarks>Easting of the upper left corner, cell width, 0, northing of the upper left corner, 0 and minus the cell height.</remarks>
  public double[]? GeoTransform { get; private set; }

  /// <summary>Whether the header names a projection itself, as those of WorldClim do.</summary>
  internal bool HasProjection { get; private set; }

  /// <summary>Reads a header.</summary>
  /// <exception cref="InvalidDataException">The text states no size, or something no raster can have.</exception>
  public static EsriRasterHeader Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    if (!IsHeader(text))
      throw new InvalidDataException("Not an Esri raster header: it does not state both NROWS and NCOLS.");

    var header = new EsriRasterHeader(text);
    double upperLeftX = 0.5, upperLeftY = 0.5, cellWidth = 1, cellHeight = 1;
    double? lowerLeftY = null;
    var isCenter = true;
    foreach (var line in Lines(text)) {
      var tokens = Tokens(line);
      if (tokens.Length < 2)
        continue;

      var (keyword, value) = (tokens[0].ToUpperInvariant(), tokens[1]);
      long Whole(long lowest, long highest)
        => TryNumber(value, out var number) && Math.Truncate(number) is var whole && whole >= lowest && whole <= highest
          ? (long)whole
          : throw new InvalidDataException($"The Esri raster header has {keyword} {value}, which should be a whole number from {lowest} to {highest}.");
      double Number() => TryNumber(value, out var number) ? number : throw new InvalidDataException($"The Esri raster header has {keyword} {value}, which should be a number.");
      double Coordinate() => Number() is var number && double.IsFinite(number) ? number : throw new InvalidDataException($"The Esri raster header has {keyword} {value}, which is no place.");

      switch (keyword) {
        case "NCOLS":
          header.Columns = (int)Whole(1, int.MaxValue);
          break;
        case "NROWS":
          header.Rows = (int)Whole(1, int.MaxValue);
          break;
        case "NBANDS":
          header.Bands = (int)Whole(1, _LARGEST_BAND_COUNT);
          break;
        case "NBITS":
          header.BitsPerSample = (int)Whole(int.MinValue, int.MaxValue) is var bits and (>= 1 and <= 8 or 16 or 32)
            ? bits
            : throw new InvalidDataException($"Esri rasters of {value} bits a sample are not supported: there are 1 to 8, 16 and 32.");
          break;
        case "PIXELTYPE":
          header.SampleType = char.ToUpperInvariant(value[0]) switch {
            'S' => EsriRasterSampleType.Signed,
            'F' => EsriRasterSampleType.Float,
            _ => EsriRasterSampleType.Unsigned,
          };
          break;
        case "BYTEORDER":
          header.IsLittleEndian = char.ToUpperInvariant(value[0]) is 'I' or 'L';
          break;
        case "LAYOUT":
          header.Layout = value.ToUpperInvariant() switch {
            "BIL" => EsriRasterLayout.Bil,
            "BIP" => EsriRasterLayout.Bip,
            "BSQ" => EsriRasterLayout.Bsq,
            _ => throw new InvalidDataException($"The Esri raster header has LAYOUT {value}, which is none of BIL, BIP and BSQ."),
          };
          break;
        case "SKIPBYTES":
          header.SkipBytes = Whole(0, int.MaxValue);
          break;
        case "BANDROWBYTES":
          header.BandRowBytes = Whole(0, int.MaxValue);
          break;
        case "TOTALROWBYTES":
          header.TotalRowBytes = Whole(0, int.MaxValue);
          break;
        case "BANDGAPBYTES":
          header.BandGapBytes = Whole(0, int.MaxValue);
          break;
        case "NODATA":
        case "NODATA_VALUE":
          header.NoData = Number();
          break;
        case "ULXMAP":
        case "XLLCENTER":
          upperLeftX = Coordinate();
          break;
        case "XLLCORNER":
          upperLeftX = Coordinate();
          isCenter = false;
          break;
        case "ULYMAP":
          upperLeftY = Coordinate();
          break;
        case "YLLCENTER":
          lowerLeftY = Coordinate();
          break;
        case "YLLCORNER":
          lowerLeftY = Coordinate();
          isCenter = false;
          break;
        case "XDIM":
          cellWidth = Coordinate();
          break;
        case "YDIM":
          cellHeight = Coordinate();
          break;
        case "CELLSIZE":
          cellWidth = cellHeight = Coordinate();
          break;
        case "PROJECTION":
          header.HasProjection = true;
          break;
      }
    }

    if (header is { SampleType: EsriRasterSampleType.Float, BitsPerSample: { } depth and not 32 })
      throw new InvalidDataException($"Esri rasters of floating-point numbers with {depth} bits are not supported: there are only those with 32.");

    if (lowerLeftY is { } bottom)
      upperLeftY = bottom + (isCenter ? header.Rows - 1 : header.Rows) * cellHeight;

    // These are what GDAL takes a silent header to say, and so what tells it that a header was silent.
    if (upperLeftX != 0.5 || upperLeftY != 0.5 || cellWidth != 1 || cellHeight != 1)
      header.GeoTransform = isCenter
        ? [upperLeftX - cellWidth * 0.5, cellWidth, 0, upperLeftY + cellHeight * 0.5, 0, -cellHeight]
        : [upperLeftX, cellWidth, 0, upperLeftY, 0, -cellHeight];

    return header;
  }

  /// <summary>Whether a text states a number of rows and one of columns, which is what makes it a header.</summary>
  internal static bool IsHeader(string text) {
    var hasRows = false;
    var hasColumns = false;
    foreach (var line in Lines(text)) {
      var tokens = Tokens(line);
      if (tokens.Length < 2 || !TryNumber(tokens[1], out _))
        continue;

      hasRows |= tokens[0].Equals("NROWS", StringComparison.OrdinalIgnoreCase);
      hasColumns |= tokens[0].Equals("NCOLS", StringComparison.OrdinalIgnoreCase);
    }

    return hasRows && hasColumns;
  }

  /// <summary>Whether a file opens with two lines of a header, one of them with a keyword nothing else opens with.</summary>
  internal static bool IsStart(ReadOnlySpan<byte> data) {
    // The last line may be cut off, and then its keyword may be as well.
    var end = data.LastIndexOf((byte)'\n');
    if (end < 0)
      return false;

    var known = 0;
    var isTelling = false;
    foreach (var line in Lines(Encoding.Latin1.GetString(data[..end]))) {
      var tokens = Tokens(line);
      if (tokens.Length == 0)
        continue;

      var isSpecific = _telling.Contains(tokens[0]);
      if (tokens.Length < 2 || !isSpecific && tokens[0].ToUpperInvariant() is not ("NROWS" or "NCOLS"))
        return false;

      isTelling |= isSpecific;
      if (++known == 2)
        return isTelling;
    }

    return false;
  }

  /// <summary>Writes a header the way GDAL does, with the low byte first and no bytes to spare.</summary>
  internal static EsriRasterHeader Create(int columns, int rows, int bands, int bits, EsriRasterSampleType type, EsriRasterLayout layout, double? noData, double[]? geoTransform) {
    var text = new StringBuilder();
    void Add(string keyword, object value) => text.Append(keyword.PadRight(15)).Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append('\n');

    Add("BYTEORDER", "I");
    Add("LAYOUT", layout.ToString().ToUpperInvariant());
    Add("NROWS", rows);
    Add("NCOLS", columns);
    Add("NBANDS", bands);
    Add("NBITS", bits);
    var bandRowBytes = ((long)columns * bits + 7) / 8;
    if (layout == EsriRasterLayout.Bil) {
      Add("BANDROWBYTES", bandRowBytes);
      Add("TOTALROWBYTES", bandRowBytes * bands);
    } else if (layout == EsriRasterLayout.Bip)
      Add("TOTALROWBYTES", ((long)columns * bits * bands + 7) / 8);

    Add("PIXELTYPE", type switch {
      EsriRasterSampleType.Signed => "SIGNEDINT",
      EsriRasterSampleType.Float => "FLOAT",
      _ => "UNSIGNEDINT",
    });

    if (noData is { } marker)
      Add("NODATA", marker);

    if (geoTransform != null) {
      Add("ULXMAP", geoTransform[0] + geoTransform[1] * 0.5);
      Add("ULYMAP", geoTransform[3] + geoTransform[5] * 0.5);
      Add("XDIM", geoTransform[1]);
      Add("YDIM", Math.Abs(geoTransform[5]));
    }

    return Parse(text.ToString());
  }

  internal static string[] Lines(string? text) => text?.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries) ?? [];

  internal static string[] Tokens(string line) => line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

  /// <summary>Reads a number, which some programs write with a decimal comma.</summary>
  internal static bool TryNumber(string text, out double value) {
    if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
      return true;

    if (!text.TrimStart('-', '+').Equals("nan", StringComparison.OrdinalIgnoreCase))
      return false;

    value = double.NaN;
    return true;
  }
}

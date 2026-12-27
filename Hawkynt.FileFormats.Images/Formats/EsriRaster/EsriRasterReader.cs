using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.EsriRaster;

/// <summary>Reads Esri rasters: the data file, its header and what else lies beside them.</summary>
public static class EsriRasterReader {

  internal const string HeaderExtension = ".hdr";
  internal const string FloatGridExtension = ".flt";

  /// <summary>The largest companion read; a colour map for every 16-bit value takes about a megabyte.</summary>
  private const int _LARGEST_COMPANION = 1 << 22;

  /// <summary>What data files are called. Elevation models such as GTOPO30 and SRTM30 use the last one.</summary>
  private static readonly string[] _dataExtensions = [".bil", ".bip", ".bsq", FloatGridExtension, ".dem"];

  /// <summary>Whether a file is an Esri raster, which only the header beside it can say.</summary>
  /// <remarks>
  /// The data opens with samples, and samples can look like any signature. So this is asked before the signatures.
  /// </remarks>
  public static bool IsLabelled(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      return false;

    var isHeader = _IsHeaderName(file);
    if (!isHeader && !_dataExtensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
      return false;

    try {
      return (isHeader ? file : _Beside(file, HeaderExtension)) is { } header && _Text(header, EsriRasterHeader.LargestSize) is { } text && EsriRasterHeader.IsHeader(text);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
      return false;
    }
  }

  /// <summary>Reads a raster, given its data file or its header.</summary>
  public static EsriRasterFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Esri raster not found.", file.FullName);

    var isHeader = _IsHeaderName(file);
    var headerFile = isHeader ? file : _Beside(file, HeaderExtension) ?? throw new FileNotFoundException("An Esri raster needs the .hdr file beside it, which says how large it is.", Path.ChangeExtension(file.FullName, HeaderExtension));
    var header = EsriRasterHeader.Parse(_Text(headerFile, EsriRasterHeader.LargestSize) ?? throw new InvalidDataException($"The .hdr file has {headerFile.Length} bytes, too many for an Esri raster header."));

    var dataFile = file;
    if (isHeader)
      dataFile = _dataExtensions.OrderByDescending(e => e == "." + header.Layout.ToString().ToLowerInvariant()).Select(e => _Beside(file, e)).FirstOrDefault(static f => f != null)
        ?? throw new FileNotFoundException($"The Esri raster header has none of the data files it could describe ({string.Join(", ", _dataExtensions)}) beside it.", Path.ChangeExtension(file.FullName, ".bil"));

    // The size settles whether header and data belong together before any of the data is read.
    var isFloatGrid = dataFile.Extension.Equals(FloatGridExtension, StringComparison.OrdinalIgnoreCase);
    EsriRasterPlan.For(header, dataFile.Length, isFloatGrid);

    string? Companion(params string[] extensions)
      => extensions.Select(e => _Beside(dataFile, e) is { } companion ? _Text(companion, _LARGEST_COMPANION) : null).FirstOrDefault(static t => t != null);

    return new(header, File.ReadAllBytes(dataFile.FullName), isFloatGrid) {
      IsHeaderMain = isHeader,
      Projection = Companion(".prj"),
      ColorMapText = Companion(".clr"),
      StatisticsText = Companion(".stx"),
      WorldFile = header.GeoTransform == null ? Companion(WorldFileExtension(dataFile.Extension), ".wld") : null,
    };
  }

  /// <summary>Refuses bytes on their own: the header says what the data is, and the data is not in the header.</summary>
  public static EsriRasterFile FromSpan(ReadOnlySpan<byte> data)
    => throw new InvalidDataException(EsriRasterHeader.IsStart(data)
      ? "This is the header of an Esri raster. The raster is in a file beside it and has to be opened by name."
      : "An Esri raster cannot be told from its data alone. It has to be opened by name, with its .hdr file beside it.");

  /// <summary>Puts a raster together from a header's text and the bytes of the data file.</summary>
  /// <param name="header">The text of the <c>.hdr</c> file.</param>
  /// <param name="data">The bytes of the data file.</param>
  public static EsriRasterFile FromParts(string header, byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(EsriRasterHeader.Parse(header), data, false);
  }

  /// <summary>What the world file beside a data file is called: the first and last letter of the extension and a w.</summary>
  internal static string WorldFileExtension(string extension) => extension.Length < 3 ? ".wld" : $".{extension[1]}{extension[^1]}w".ToLowerInvariant();

  private static bool _IsHeaderName(FileInfo file) => file.Extension.Equals(HeaderExtension, StringComparison.OrdinalIgnoreCase);

  /// <summary>The file of the same name with another extension, in small or capital letters.</summary>
  private static FileInfo? _Beside(FileInfo file, string extension) {
    foreach (var spelling in (IEnumerable<string>)[extension, extension.ToUpperInvariant()])
      if (new FileInfo(Path.ChangeExtension(file.FullName, spelling)) is { Exists: true } companion)
        return companion;

    return null;
  }

  /// <summary>The text of a file, a character a byte so that it can be written back as it was.</summary>
  private static string? _Text(FileInfo file, int limit) => file.Length > limit ? null : File.ReadAllText(file.FullName, Encoding.Latin1);
}

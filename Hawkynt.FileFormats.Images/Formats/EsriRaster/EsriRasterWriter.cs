using System;
using System.IO;
using System.Text;

namespace FileFormat.EsriRaster;

/// <summary>Writes Esri rasters: the data file, its header and what else belongs beside them.</summary>
public static class EsriRasterWriter {

  /// <summary>The bytes of the main file: the samples, or the header where that is what the raster is called by.</summary>
  public static byte[] ToBytes(EsriRasterFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.IsHeaderMain ? _Bytes(file.Header.Text) : file.Data[..];
  }

  /// <summary>Writes the files beside the main one, without which nothing can read it.</summary>
  /// <remarks>
  /// A colour map or statistics left there by an earlier raster of the same name would be taken for this one's
  /// and are deleted, as GDAL does.
  /// </remarks>
  public static void WriteCompanions(EsriRasterFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    string Beside(string extension) => Path.ChangeExtension(target.FullName, extension);

    var dataExtension = target.Extension;
    if (file.IsHeaderMain) {
      dataExtension = "." + file.Header.Layout.ToString().ToLowerInvariant();
      File.WriteAllBytes(Beside(dataExtension), file.Data);
    } else
      File.WriteAllBytes(Beside(EsriRasterReader.HeaderExtension), _Bytes(file.Header.Text));

    if (file.Projection != null)
      File.WriteAllBytes(Beside(".prj"), _Bytes(file.Projection));
    if (file.WorldFile != null)
      File.WriteAllBytes(Beside(EsriRasterReader.WorldFileExtension(dataExtension)), _Bytes(file.WorldFile));

    _WriteOrDelete(Beside(".clr"), file.ColorMapText, static text => EsriRasterColor.Parse(text).Length > 0);
    _WriteOrDelete(Beside(".stx"), file.StatisticsText, static text => EsriRasterStatistics.Parse(text).Length > 0);
  }

  private static void _WriteOrDelete(string path, string? text, Func<string, bool> isOne) {
    if (text != null)
      File.WriteAllBytes(path, _Bytes(text));
    else if (File.Exists(path) && isOne(File.ReadAllText(path, Encoding.Latin1)))
      File.Delete(path);
  }

  private static byte[] _Bytes(string text) => Encoding.Latin1.GetBytes(text);
}

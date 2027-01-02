using System;
using System.IO;
using System.Text;

namespace FileFormat.MetaRaster;

/// <summary>Writes rasters in the Meta Raster Format.</summary>
public static class MetaRasterWriter {

  private const int _BLOCK = 512;
  private const string _ARCHIVED_NAME = "raster";

  /// <summary>The bytes of the main file: the header where the others go beside it, else an archive of all three.</summary>
  public static byte[] ToBytes(MetaRasterFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var (header, index, data) = file.Pack();
    var text = Encoding.UTF8.GetBytes(header.ToString());
    if (file.HasCompanions)
      return text;

    using var archive = new MemoryStream();
    _Add(archive, _ARCHIVED_NAME + MetaRasterReader.HeaderExtension, text);
    _Add(archive, _ARCHIVED_NAME + MetaRasterReader.IndexExtension, index);
    _Add(archive, _ARCHIVED_NAME + header.DataExtension, data);
    archive.Write(new byte[2 * _BLOCK]);
    return archive.ToArray();
  }

  /// <summary>Writes the index and the tiles beside the header.</summary>
  public static void WriteCompanions(MetaRasterFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    if (!file.HasCompanions)
      return;

    var (header, index, data) = file.Pack();
    File.WriteAllBytes(Path.ChangeExtension(target.FullName, MetaRasterReader.IndexExtension), index);
    File.WriteAllBytes(Path.ChangeExtension(target.FullName, header.DataExtension), data);
  }

  /// <summary>Adds a file to a ustar archive, without a date so that the same raster makes the same bytes.</summary>
  private static void _Add(Stream archive, string name, byte[] content) {
    var head = new byte[_BLOCK];
    void Put(int at, string text) => Encoding.ASCII.GetBytes(text, head.AsSpan(at));

    Put(0, name);
    Put(100, "0000644");
    Put(108, "0000000");
    Put(116, "0000000");
    Put(124, Convert.ToString(content.Length, 8).PadLeft(11, '0'));
    Put(136, "00000000000");
    Put(148, "        ");
    Put(156, "0");
    Put(257, "ustar\000");
    var sum = 0;
    foreach (var value in head)
      sum += value;

    Put(148, Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ");
    archive.Write(head);
    archive.Write(content);
    archive.Write(new byte[(_BLOCK - content.Length % _BLOCK) % _BLOCK]);
  }
}

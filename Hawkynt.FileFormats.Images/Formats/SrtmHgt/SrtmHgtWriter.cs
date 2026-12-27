using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace FileFormat.SrtmHgt;

/// <summary>Writes SRTM tiles, plain, under gzip or in a zip archive.</summary>
public static class SrtmHgtWriter {

  /// <summary>The oldest time a zip entry can have; a tile does not say when it was made.</summary>
  private static readonly DateTimeOffset _entryTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

  /// <summary>Writes a tile in the container it names.</summary>
  public static byte[] ToBytes(SrtmHgtFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var posts = _Posts(file);
    if (file.Container == SrtmHgtContainer.None)
      return posts;

    var name = (file.Tile?.ToString() ?? "tile") + file.SampleType switch {
      SrtmHgtSampleType.Int16 => ".hgt",
      SrtmHgtSampleType.Float32 => ".hgts",
      _ => ".raw",
    };

    using var result = new MemoryStream();
    if (file.Container == SrtmHgtContainer.Gzip) {
      using (var gzip = new GZipStream(result, CompressionLevel.Optimal, leaveOpen: true))
        gzip.Write(posts);

      return _WithName(result.ToArray(), name);
    }

    using (var archive = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true)) {
      var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
      entry.LastWriteTime = _entryTime;
      using var target = entry.Open();
      target.Write(posts);
    }

    return result.ToArray();
  }

  /// <summary>Puts the name of what a gzip stream holds into its header, which <see cref="GZipStream"/> leaves without one.</summary>
  private static byte[] _WithName(ReadOnlySpan<byte> gzip, string name) {
    const int head = 10;
    byte[] result = [.. gzip[..head], .. Encoding.ASCII.GetBytes(name), 0, .. gzip[head..]];
    result[3] |= 8;
    return result;
  }

  private static byte[] _Posts(SrtmHgtFile file) {
    switch (file.SampleType) {
      case SrtmHgtSampleType.Byte:
        return file.Bytes[..];
      case SrtmHgtSampleType.Int16: {
        var result = new byte[file.Elevations.Length * sizeof(short)];
        var target = MemoryMarshal.Cast<byte, short>(result.AsSpan());
        file.Elevations.AsSpan().CopyTo(target);
        if (BitConverter.IsLittleEndian)
          BinaryPrimitives.ReverseEndianness(target, target);

        return result;
      }
      default: {
        var result = new byte[file.FractionalElevations.Length * sizeof(float)];
        var target = MemoryMarshal.Cast<byte, int>(result.AsSpan());
        MemoryMarshal.Cast<float, int>(file.FractionalElevations.AsSpan()).CopyTo(target);
        if (BitConverter.IsLittleEndian)
          BinaryPrimitives.ReverseEndianness(target, target);

        return result;
      }
    }
  }
}

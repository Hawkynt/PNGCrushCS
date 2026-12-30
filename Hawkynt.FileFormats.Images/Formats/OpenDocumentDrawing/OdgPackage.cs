using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>Takes a package apart and puts one together.</summary>
internal static class OdgPackage {

  /// <summary>The most bytes the parts of one package may unpack to.</summary>
  private const long _MaximumSize = 512L * 1024 * 1024;

  private const int _MaximumParts = 65536;

  /// <summary>The time every part is given, so that the same drawing always makes the same file.</summary>
  private static readonly DateTimeOffset _PartTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

  public static bool IsPackage(ReadOnlySpan<byte> data) => data.StartsWith("PK\u0003\u0004"u8);

  public static IReadOnlyList<OdgPart> Read(byte[] data) {
    try {
      using var archive = new ZipArchive(new MemoryStream(data, false), ZipArchiveMode.Read, false, Encoding.UTF8);
      if (archive.Entries.Count > _MaximumParts)
        throw new InvalidDataException($"The package has {archive.Entries.Count} parts, more than any drawing needs.");

      var parts = new List<OdgPart>(archive.Entries.Count);
      var left = _MaximumSize;
      foreach (var entry in archive.Entries) {
        var part = _Unpack(entry, left);
        left -= part.Length;
        parts.Add(new(entry.FullName, part));
      }

      return parts;
    } catch (Exception failure) when (failure is NotSupportedException or ArgumentException or IOException) {
      throw new InvalidDataException($"The package is damaged: {failure.Message}", failure);
    }
  }

  /// <summary>Unpacks one part, going by what comes out of it and not by the size it announces.</summary>
  private static byte[] _Unpack(ZipArchiveEntry entry, long limit) {
    using var packed = entry.Open();
    using var unpacked = new MemoryStream();
    var buffer = new byte[81920];
    for (int count; (count = packed.Read(buffer)) > 0;) {
      if (unpacked.Length + count > limit)
        throw new InvalidDataException($"The package unpacks to more than {_MaximumSize >> 20} MB.");

      unpacked.Write(buffer, 0, count);
    }

    if (unpacked.Length != entry.Length)
      throw new InvalidDataException($"The part {entry.FullName} announces {entry.Length} bytes and has {unpacked.Length}.");

    return unpacked.ToArray();
  }

  public static byte[] Write(IReadOnlyList<OdgPart> parts) {
    using var memory = new MemoryStream();
    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true, Encoding.UTF8)) {
      // The media type has to come first and unpacked, so that it can be read without a ZIP library.
      foreach (var part in parts.OrderBy(part => part.Name == OdgNames.MimeTypePart ? 0 : 1)) {
        var isPacked = part.Name == OdgNames.MimeTypePart || part.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || part.Data.Length == 0;
        var entry = archive.CreateEntry(part.Name, isPacked ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
        entry.LastWriteTime = _PartTime;
        using var stream = entry.Open();
        stream.Write(part.Data);
      }
    }

    return memory.ToArray();
  }
}

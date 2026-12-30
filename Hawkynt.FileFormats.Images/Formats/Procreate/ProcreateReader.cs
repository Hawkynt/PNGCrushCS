using System;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Procreate;

/// <summary>Reads Procreate documents from bytes, streams, or file paths.</summary>
public static class ProcreateReader {

  /// <summary>Above this many pixels a canvas has to come with a fitting number of bytes.</summary>
  private const long _PlausiblePixels = 1L << 24;

  private const int _PixelsPerByte = 4096;

  public static ProcreateFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Procreate document not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static ProcreateFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static ProcreateFile FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static ProcreateFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (!data.AsSpan().StartsWith("PK"u8))
      throw new InvalidDataException("A Procreate document is a ZIP package, this is none.");

    using var package = new ProcreatePackage(data);
    var document = ProcreateDocument.Read(package.ReadDocument());
    var pixels = (long)document.CanvasWidth * document.CanvasHeight;
    if (pixels > _PlausiblePixels && pixels / _PixelsPerByte > data.Length)
      throw new InvalidDataException($"A canvas of {document.CanvasWidth} by {document.CanvasHeight} pixels does not come in {data.Length} bytes.");

    return new(data, document);
  }

  /// <summary>Whether the parts at the start of a package have the names that only Procreate gives.</summary>
  internal static bool HasSignature(ReadOnlySpan<byte> header) {
    // The parts come in any order, and tiles are most of them.
    for (var i = 0; i < 64 && header.Length >= 30 && header.StartsWith("PK\u0003\u0004"u8); ++i) {
      var length = header[26] | header[27] << 8;
      if (length > header.Length - 30)
        return false;

      var name = Encoding.UTF8.GetString(header.Slice(30, length));
      if (name == ProcreatePackage.DocumentPart || name.IndexOf('/') == 36 && Guid.TryParseExact(name[..36], "D", out _) && ProcreatePackage.TryParseTile(name, out _, out _, out _, out _))
        return true;

      var next = header[(30 + length)..].IndexOf("PK\u0003\u0004"u8);
      if (next < 0)
        return false;
      header = header[(30 + length + next)..];
    }

    return false;
  }
}

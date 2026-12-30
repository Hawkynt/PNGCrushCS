using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Fpx;
using FileFormat.OpenDocumentDrawing;

namespace FileFormat.Visio;

/// <summary>Reads Visio drawings from bytes, streams, or file paths.</summary>
public static class VisioReader {

  public static VisioFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Drawing not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static VisioFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static VisioFile FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static VisioFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var (kind, document) = OdgPackage.IsPackage(data) ? (VisioKind.Package, VisioXml.ReadPackage(data))
      : CompoundFile.HasSignature(data) ? (VisioKind.Binary, VisioBinary.Read(data))
      : _IsXml(data) ? (VisioKind.Xml, VisioXml.ReadFlat(data))
      : throw new InvalidDataException("Not a Visio drawing: it is neither a package nor a compound file nor XML.");
    if (document.Pictures.Count == 0)
      throw new InvalidDataException("The drawing has neither pages nor masters to look at.");

    return new(kind, document, data);
  }

  private static bool _IsXml(ReadOnlySpan<byte> data) {
    if (data.StartsWith("\uFEFF"u8))
      data = data[3..];
    return data.TrimStart(" \t\r\n"u8).StartsWith("<"u8) || data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]);
  }

  /// <summary>Whether a file, or as much of it as is there, is a Visio drawing.</summary>
  /// <remarks>
  /// Packages and compound files hold all kinds of things; what they are shows in the list of their parts, which
  /// may stand at the end. Asked before FlashPix, which takes any compound file.
  /// </remarks>
  internal static bool? HasSignature(ReadOnlySpan<byte> header) {
    if (OdgPackage.IsPackage(header))
      return VisioXml.IsPackage(header) ? true : null;
    if (CompoundFile.HasSignature(header))
      return VisioBinary.IsDrawing(header) ? true : null;
    if (!_IsXml(header))
      return header.Length < 8 ? null : false;

    var start = header[..Math.Min(header.Length, 1024)];
    return start.IndexOf("<VisioDocument"u8) >= 0 && start.IndexOf("http://schemas.microsoft.com/visio/"u8) >= 0 ? true : null;
  }
}

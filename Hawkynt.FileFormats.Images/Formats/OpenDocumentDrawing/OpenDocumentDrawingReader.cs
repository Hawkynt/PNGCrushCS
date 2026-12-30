using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>Reads drawings from bytes, streams, or file paths.</summary>
public static class OpenDocumentDrawingReader {

  public static OpenDocumentDrawingFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Drawing not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static OpenDocumentDrawingFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static OpenDocumentDrawingFile FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static OpenDocumentDrawingFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (OdgPackage.IsPackage(data)) {
      var parts = OdgPackage.Read(data);
      return new(_KindOf(parts), new(parts), data);
    }

    if (!_MayBeXml(data))
      throw new InvalidDataException("Not a drawing: it is neither a package nor XML.");

    var root = OdgNode.Read(data, "The file");
    if (root.Name != "office:document")
      throw new InvalidDataException("The file is XML, but not an office document.");
    if (root["office:mimetype"] is { } type)
      _ = OdgNames.KindOf(type);
    return new(OpenDocumentDrawingKind.Flat, new(root), data);
  }

  private static OpenDocumentDrawingKind _KindOf(IReadOnlyList<OdgPart> parts) {
    // The media type is stated twice, and old programs left out the first one.
    if (parts.FirstOrDefault(part => part.Name == OdgNames.MimeTypePart) is { Data: { } type })
      return OdgNames.KindOf(Encoding.ASCII.GetString(type).Trim());

    if (parts.FirstOrDefault(part => part.Name == OdgNames.ManifestPart) is { Data: { } manifest })
      foreach (var entry in OdgNode.Read(manifest, OdgNames.ManifestPart).Children)
        if (entry["manifest:full-path"] == "/" && entry["manifest:media-type"] is { Length: > 0 } stated)
          return OdgNames.KindOf(stated);

    return OpenDocumentDrawingKind.Drawing;
  }

  private static bool _MayBeXml(ReadOnlySpan<byte> data) {
    if (data.StartsWith("\uFEFF"u8))
      data = data[3..];
    return data.TrimStart(" \t\r\n"u8).StartsWith("<"u8) || data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]);
  }

  /// <summary>Whether the first bytes of a file say that it is a drawing.</summary>
  internal static bool HasSignature(ReadOnlySpan<byte> header) {
    if (!OdgPackage.IsPackage(header))
      return _MayBeXml(header) && header[..Math.Min(header.Length, 16384)] is var start && start.IndexOf("office:mimetype=\"application/vnd.oasis.opendocument.graphics"u8) >= 0;

    // The media type comes first in a package, and unpacked. A field some programs put in between moves it.
    if (header.Length < 38 || !header[30..].StartsWith("mimetype"u8))
      return false;

    var type = header[Math.Min(header.Length, 38 + header[28] + (header[29] << 8))..];
    return type.StartsWith("application/vnd.oasis.opendocument.graphics"u8) || type.StartsWith("application/vnd.sun.xml.draw"u8);
  }
}

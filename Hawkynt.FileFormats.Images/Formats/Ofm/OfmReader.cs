using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Bmp;
using FileFormat.Core;
using FileFormat.Fpx;

namespace FileFormat.Ofm;

/// <summary>Reads the preview and the object inventory out of a Melco DesignShop OFM.</summary>
/// <remarks>
/// The container is read with the package's compound-file reader. The <c>Design Icon</c> stream is a
/// little-endian 32-bit value followed by a complete BMP file, which the BMP reader decodes. The
/// <c>EdsIV Object</c> stream is an MFC <c>CArchive</c>: a class is introduced by the tag
/// <c>FF FF</c>, a 16-bit schema number, a 16-bit name length and the ASCII name; only those
/// introductions are collected here.
/// </remarks>
public static class OfmReader {

  public static OfmFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("OFM file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static OfmFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static OfmFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static OfmFile FromSpan(ReadOnlySpan<byte> data) {
    var container = new CompoundFile(data);
    byte[]? objects = null;
    byte[]? icon = null;
    var names = new List<string>();
    foreach (var (path, entry) in container.Streams()) {
      if (entry.Type != CompoundFile.EntryStream)
        continue;

      names.Add(path);
      if (path == "/" + OfmFile.ObjectStreamName)
        objects = container.Read(entry);
      else if (path == "/" + OfmFile.IconStreamName)
        icon = container.Read(entry);
    }

    if (objects == null)
      throw new InvalidDataException($"Not a DesignShop OFM: the compound file has no '{OfmFile.ObjectStreamName}' stream.");
    if (icon == null)
      throw new InvalidDataException($"OFM has no '{OfmFile.IconStreamName}' stream, and its stitches are generated from objects this reader cannot expand.");
    if (icon.Length < 4 + 2 || icon[4] != (byte)'B' || icon[5] != (byte)'M')
      throw new InvalidDataException("OFM design icon is not a 32-bit prefix followed by a BMP.");

    RawImage picture;
    try {
      picture = BmpFile.ToRawImage(BmpReader.FromSpan(icon.AsSpan(4)));
    } catch (Exception error) when (error is not InvalidDataException) {
      throw new InvalidDataException("OFM design icon is not a readable BMP: " + error.Message, error);
    }

    return new OfmFile {
      Icon = picture,
      IconPrefix = BinaryPrimitives.ReadUInt32LittleEndian(icon),
      ObjectClasses = ReadClassNames(objects),
      StreamNames = names,
    };
  }

  /// <summary>Whether a compound file has the DesignShop object stream; null when the bytes are too few to tell.</summary>
  internal static bool? HasObjectStream(ReadOnlySpan<byte> data) {
    try {
      foreach (var (path, entry) in new CompoundFile(data).Streams())
        if (entry.Type == CompoundFile.EntryStream && path == "/" + OfmFile.ObjectStreamName)
          return true;

      return false;
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>The class names an MFC archive introduces, in order.</summary>
  internal static List<string> ReadClassNames(ReadOnlySpan<byte> archive) {
    var names = new List<string>();
    for (var at = 0; at + 6 < archive.Length; ++at) {
      if (archive[at] != 0xFF || archive[at + 1] != 0xFF)
        continue;

      var length = BinaryPrimitives.ReadUInt16LittleEndian(archive[(at + 4)..]);
      if (length is < 2 or > 64 || at + 6 + length > archive.Length)
        continue;

      var name = archive.Slice(at + 6, length);
      if (name[0] != (byte)'C' || !_IsIdentifier(name))
        continue;

      names.Add(Encoding.ASCII.GetString(name));
      at += 5 + length;
    }

    return names;
  }

  private static bool _IsIdentifier(ReadOnlySpan<byte> name) {
    foreach (var b in name)
      if (!(b is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9' or (byte)'_'))
        return false;

    return true;
  }
}

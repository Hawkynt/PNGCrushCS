using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.TrueType;

namespace FileFormat.FontCollection;

/// <summary>Reads the header of a font collection and the fonts it points at.</summary>
public static class FontCollectionReader {

  private const int _HeaderSize = 12;

  /// <summary>The tag a version 2 header states where there is a signature.</summary>
  private const uint _SignatureTag = 0x44534947;

  public static FontCollectionFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Font collection not found.", file.FullName);

    return _Read(File.ReadAllBytes(file.FullName));
  }

  public static FontCollectionFile FromStream(Stream stream) => _Read(StreamBytes.ReadAll(stream));

  public static FontCollectionFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static FontCollectionFile FromSpan(ReadOnlySpan<byte> data)
    // The tables are parts of the copy, so nothing is copied for what is no collection.
    => _IsCollection(data) ? _Read(data.ToArray()) : throw _NoCollection();

  private static bool _IsCollection(ReadOnlySpan<byte> data)
    => data.Length >= _HeaderSize && BinaryPrimitives.ReadUInt32BigEndian(data) == TrueTypeFile.CollectionTag;

  private static InvalidDataException _NoCollection() => new("A font collection opens with ttcf, a version and a count of fonts, which this does not.");

  private static FontCollectionFile _Read(byte[] file) {
    ReadOnlySpan<byte> data = file;
    if (!_IsCollection(data))
      throw _NoCollection();

    var major = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
    if (major is not (1 or 2))
      throw new InvalidDataException($"A font collection has version 1 or 2, not {major}.");

    var count = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    if (count == 0 || count > (uint)(data.Length - _HeaderSize) / 4)
      throw new InvalidDataException($"A collection of {count} fonts is not one a file of {data.Length} bytes holds.");

    var fonts = new SfntFont[count];
    for (var i = 0; i < fonts.Length; ++i) {
      var directory = BinaryPrimitives.ReadUInt32BigEndian(data[(_HeaderSize + i * 4)..]);
      if (directory > (uint)data.Length)
        throw new InvalidDataException($"Font {i} is stated at {directory}, past the end of a file of {data.Length} bytes.");

      try {
        fonts[i] = SfntFont.FromBytes(file, (int)directory);
      } catch (InvalidDataException ex) {
        throw new InvalidDataException($"Font {i} of the collection cannot be read: {ex.Message}", ex);
      }
    }

    return new() { MajorVersion = major, Fonts = fonts, Signature = major == 2 ? _Signature(file, _HeaderSize + fonts.Length * 4) : default };
  }

  /// <summary>The signature a version 2 header points at. One that is not there takes nothing from the fonts.</summary>
  private static ReadOnlyMemory<byte> _Signature(byte[] file, int at) {
    if (at + 12 > file.Length || BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at)) != _SignatureTag)
      return default;

    var length = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 4));
    var offset = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8));
    return offset <= (uint)file.Length && length <= (uint)file.Length - offset
      ? file.AsMemory((int)offset, (int)length)
      : default;
  }
}

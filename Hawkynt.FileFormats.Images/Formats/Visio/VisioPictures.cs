using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.EmbeddedPicture;
using FileFormat.Fpx;

namespace FileFormat.Visio;

/// <summary>Turns what a drawing brings along into files other readers take.</summary>
internal static class VisioPictures {

  private const int _BitmapHeaderSize = 14, _PlaceableHeaderSize = 22;

  public static VisioForeign Of(byte[] data, bool isObject) {
    if (isObject && CompoundFile.HasSignature(data) && _Presentation(data) is { } presentation)
      data = presentation;
    return new(_WithHeader(data), isObject);
  }

  /// <summary>Puts the header in front that a bitmap or an old metafile lacks when it is not a file.</summary>
  private static byte[] _WithHeader(byte[] data) {
    if (data.Length >= 40 && BinaryPrimitives.ReadUInt32LittleEndian(data) is var size and (40 or 52 or 56 or 108 or 124) && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12)) == 1) {
      var bits = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14));
      var used = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(32));
      var colours = used == 0 && bits <= 8 ? 1L << bits : used;
      var masks = size == 40 && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16)) == 3 ? 12 : 0;
      var pixels = _BitmapHeaderSize + size + masks + 4 * colours;
      if (pixels > data.Length + _BitmapHeaderSize)
        return data;

      var file = new byte[_BitmapHeaderSize + data.Length];
      "BM"u8.CopyTo(file);
      BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
      BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), (int)pixels);
      data.CopyTo(file, _BitmapHeaderSize);
      return file;
    }

    // A metafile without the header that tells its size.
    if (EmbeddedPictureReader.IsRecognised(data) && data[0] is 1 or 2 && data[1] == 0) {
      var file = new byte[_PlaceableHeaderSize + data.Length];
      BinaryPrimitives.WriteUInt32LittleEndian(file, 0x9AC6CDD7);
      BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(10), 1000);
      BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(12), 1000);
      BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(14), 1000);
      ushort sum = 0;
      for (var i = 0; i < 20; i += 2)
        sum ^= BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(i));
      BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(20), sum);
      data.CopyTo(file, _PlaceableHeaderSize);
      return file;
    }

    return data;
  }

  /// <summary>The picture an embedded object keeps of itself, or null.</summary>
  /// <remarks>[MS-OLEDS] 2.3.4: the format, the device, four numbers, the size of the picture and its length.</remarks>
  private static byte[]? _Presentation(byte[] data) {
    try {
      var compound = new CompoundFile(data);
      foreach (var stream in compound.Streams().Where(stream => stream.Key.Contains("\u0002OlePres", StringComparison.Ordinal))) {
        var bytes = compound.Read(stream.Value);
        if (bytes.Length < 12 || BinaryPrimitives.ReadInt32LittleEndian(bytes) != -1)
          continue;

        var device = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8));
        var at = 12L + (device >= 4 ? device - 4 : 0) + 24;
        if (at + 4 > bytes.Length)
          continue;

        var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)at));
        if (length > 0 && at + 4 + length <= bytes.Length)
          return bytes.AsSpan((int)at + 4, (int)length).ToArray();
      }
    } catch (InvalidDataException) {
      // Then the object has no picture to show.
    }

    return null;
  }
}

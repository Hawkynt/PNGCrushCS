using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using FileFormat.Codecs.Lzma;
using FileFormat.Core;
using FileFormat.ScientificVolume;

namespace FileFormat.VtkImage;

/// <summary>Reads XML VTK image data (<c>.vti</c>), as <c>vtkXMLImageDataReader</c> and <c>vtkXMLDataParser</c> do.</summary>
/// <remarks>
/// Arrays are ASCII, base64 in their element, or in the <c>AppendedData</c> section (raw bytes or base64) at the
/// <c>offset</c> they give. Binary data starts with a header of whole numbers as wide as <c>header_type</c> says:
/// without a compressor the byte count, with one the number of blocks, the block size, the size of the last block
/// (0 for a whole one) and the compressed size of every block, the blocks following. In base64 a compressed
/// array's header is encoded on its own and the blocks after it; an uncompressed array is encoded in one piece.
/// </remarks>
internal static class VtkXmlReader {

  public static VtkImageFile Read(ReadOnlySpan<byte> data) {
    var appendedAt = data.IndexOf("<AppendedData"u8);
    var text = Encoding.UTF8.GetString(appendedAt < 0 ? data : data[..appendedAt]);
    if (appendedAt >= 0)
      text += "</VTKFile>";

    XElement root;
    try {
      using var reader = XmlReader.Create(new StringReader(text), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
      root = XElement.Load(reader);
    } catch (XmlException failure) {
      throw new InvalidDataException($"The XML of the VTK file is broken: {failure.Message}", failure);
    }

    if (root.Name.LocalName != "VTKFile")
      throw new InvalidDataException("An XML VTK file has a VTKFile element at its root.");
    if ((string?)root.Attribute("type") is not "ImageData")
      throw new InvalidDataException($"This VTK file holds {(string?)root.Attribute("type") ?? "nothing it names"}, not ImageData.");

    var isBigEndian = (string?)root.Attribute("byte_order") switch {
      null or "LittleEndian" => false,
      "BigEndian" => true,
      var other => throw new InvalidDataException($"\"{other}\" is no byte order."),
    };
    var headerSize = (string?)root.Attribute("header_type") switch {
      null or "UInt32" => 4,
      "UInt64" => 8,
      var other => throw new InvalidDataException($"\"{other}\" is no header type."),
    };
    var compressor = (string?)root.Attribute("compressor") switch {
      null or "" => VtkCompressor.None,
      "vtkZLibDataCompressor" => VtkCompressor.ZLib,
      "vtkLZ4DataCompressor" => VtkCompressor.Lz4,
      "vtkLZMADataCompressor" => VtkCompressor.Lzma,
      var other => throw new InvalidDataException($"\"{other}\" is a compressor this reader does not know."),
    };

    var image = root.Element("ImageData") ?? throw new InvalidDataException("The file has no ImageData element.");
    var whole = _Ints((string?)image.Attribute("WholeExtent") ?? throw new InvalidDataException("ImageData has no WholeExtent."), 6, "WholeExtent");
    var dimensions = new[] { whole[1] - whole[0] + 1, whole[3] - whole[2] + 1, whole[5] - whole[4] + 1 };
    if (dimensions.Any(static d => d < 1))
      throw new InvalidDataException($"WholeExtent {string.Join(" ", whole)} is no image.");

    var appended = appendedAt < 0 ? null : new Appended(data, appendedAt);
    var context = new Context(isBigEndian, headerSize, compressor, appended);
    var pointCount = (long)dimensions[0] * dimensions[1] * dimensions[2];
    var cellDimensions = dimensions.Select(static d => Math.Max(1, d - 1)).ToArray();

    var points = new List<VtkDataArray>();
    var cells = new List<VtkDataArray>();
    string? active = null;
    foreach (var piece in image.Elements("Piece")) {
      var extent = _Ints((string?)piece.Attribute("Extent") ?? throw new InvalidDataException("A piece has no Extent."), 6, "Extent");
      for (var axis = 0; axis < 3; ++axis)
        if (extent[axis * 2] < whole[axis * 2] || extent[axis * 2 + 1] > whole[axis * 2 + 1] || extent[axis * 2] > extent[axis * 2 + 1])
          throw new InvalidDataException($"The piece of extent {string.Join(" ", extent)} lies outside {string.Join(" ", whole)}.");

      var pointData = piece.Element("PointData");
      active ??= (string?)pointData?.Attribute("Scalars");
      _Place(points, pointData, context, extent, whole, false);
      _Place(cells, piece.Element("CellData"), context, extent, whole, true);
    }

    return new() {
      Width = dimensions[0],
      Height = dimensions[1],
      Depth = dimensions[2],
      ExtentStart = [whole[0], whole[2], whole[4]],
      Spacing = _Doubles((string?)image.Attribute("Spacing") ?? "1 1 1", 3, "Spacing"),
      Origin = _Doubles((string?)image.Attribute("Origin") ?? "0 0 0", 3, "Origin"),
      Direction = image.Attribute("Direction") is { } direction ? _Doubles(direction.Value, 9, "Direction") : null,
      Version = (string?)root.Attribute("version") ?? "",
      PointArrays = points,
      CellArrays = cells,
      ActiveScalars = active,
      Encoding = _EncodingOf(image, appended),
      Compressor = compressor,
    };

    void _Place(List<VtkDataArray> into, XElement? section, Context context, int[] extent, int[] whole, bool isCells) {
      if (section == null)
        return;

      var size = isCells ? cellDimensions : dimensions;
      var pieceSize = new int[3];
      var offset = new int[3];
      for (var axis = 0; axis < 3; ++axis) {
        var length = extent[axis * 2 + 1] - extent[axis * 2] + 1;
        pieceSize[axis] = isCells ? Math.Max(1, length - 1) : length;
        offset[axis] = extent[axis * 2] - whole[axis * 2];
      }

      var tuples = (long)pieceSize[0] * pieceSize[1] * pieceSize[2];
      foreach (var element in section.Elements("DataArray")) {
        var name = (string?)element.Attribute("Name") ?? "";
        var typeName = (string?)element.Attribute("type") ?? throw new InvalidDataException($"The array \"{name}\" has no type.");
        if (typeName is "String")
          continue;

        var type = VtkTypes.FromXml(typeName) ?? throw new InvalidDataException($"\"{typeName}\" is no number type of a VTK array.");
        var components = (int?)element.Attribute("NumberOfComponents") ?? 1;
        if (components is < 1 or > 1 << 10)
          throw new InvalidDataException($"The array \"{name}\" has {components} components.");

        var bytesPer = VolumeSamples.BytesPer(type) * components;
        var expected = checked(tuples * bytesPer);
        if (expected > int.MaxValue - 64)
          throw new InvalidDataException($"The array \"{name}\" is larger than this reader holds.");

        var values = _Values(element, type, (int)expected, context, name);
        var target = into.FirstOrDefault(a => a.Name == name && a.Type == type && a.Components == components);
        if (target == null) {
          var full = checked((long)size[0] * size[1] * size[2] * bytesPer);
          target = new(name, type, components, new byte[full], VtkArrayKind.Field);
          into.Add(target);
        }

        for (var z = 0; z < pieceSize[2]; ++z)
          for (var y = 0; y < pieceSize[1]; ++y) {
            var from = ((long)z * pieceSize[1] + y) * pieceSize[0] * bytesPer;
            var to = (((long)(z + offset[2]) * size[1] + y + offset[1]) * size[0] + offset[0]) * bytesPer;
            values.AsSpan((int)from, pieceSize[0] * bytesPer).CopyTo(target.Data.AsSpan((int)to));
          }
      }
    }
  }

  private static VtkEncoding _EncodingOf(XElement image, Appended? appended) {
    var format = image.Descendants("DataArray").Select(static a => (string?)a.Attribute("format")).FirstOrDefault();
    return format switch {
      "ascii" => VtkEncoding.XmlAscii,
      "binary" => VtkEncoding.XmlBinary,
      _ => appended is { IsBase64: true } ? VtkEncoding.XmlAppendedBase64 : VtkEncoding.XmlAppendedRaw,
    };
  }

  private sealed record Context(bool IsBigEndian, int HeaderSize, VtkCompressor Compressor, Appended? Appended);

  /// <summary>The <c>AppendedData</c> section: what follows its <c>_</c>.</summary>
  private sealed class Appended {
    public readonly byte[] Bytes;
    public readonly bool IsBase64;

    public Appended(ReadOnlySpan<byte> data, int at) {
      var tagEnd = data[at..].IndexOf((byte)'>');
      if (tagEnd < 0)
        throw new InvalidDataException("The AppendedData element is cut off.");

      var tag = Encoding.Latin1.GetString(data.Slice(at, tagEnd));
      this.IsBase64 = tag.Contains("encoding=\"base64\"", StringComparison.Ordinal);
      if (!this.IsBase64 && !tag.Contains("encoding=\"raw\"", StringComparison.Ordinal))
        throw new InvalidDataException("AppendedData is encoded as raw or base64.");

      var start = at + tagEnd + 1;
      var underscore = data[start..].IndexOf((byte)'_');
      if (underscore < 0)
        throw new InvalidDataException("The appended data does not start with \"_\".");

      start += underscore + 1;
      var rest = data[start..];
      if (this.IsBase64) {
        var end = rest.IndexOf("</AppendedData>"u8);
        rest = end < 0 ? rest : rest[..end];
      }

      this.Bytes = rest.ToArray();
    }
  }

  /// <summary>The bytes of an array, little-endian.</summary>
  private static byte[] _Values(XElement element, VolumeSampleType type, int expected, Context context, string name) {
    var format = (string?)element.Attribute("format") ?? throw new InvalidDataException($"The array \"{name}\" has no format.");
    byte[] values;
    switch (format) {
      case "ascii": {
        var words = element.Value.Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var count = expected / VolumeSamples.BytesPer(type);
        if (words.Length < count)
          throw new InvalidDataException($"The array \"{name}\" has {words.Length} numbers of {count}.");

        values = new byte[expected];
        for (var i = 0; i < count; ++i)
          VolumeSamples.Write(values, i, type, false, VtkLegacyReader.ParseNumber(words[i]) ?? throw new InvalidDataException($"\"{words[i]}\" is no number."));
        return values;
      }
      case "binary":
        values = _FromBase64(_Base64Bytes(element.Value), 0, expected, context, name);
        break;
      case "appended": {
        var appended = context.Appended ?? throw new InvalidDataException($"The array \"{name}\" is appended, and the file has no AppendedData.");
        var offset = (long?)element.Attribute("offset") ?? throw new InvalidDataException($"The appended array \"{name}\" has no offset.");
        if (offset < 0 || offset > appended.Bytes.Length)
          throw new InvalidDataException($"The appended array \"{name}\" lies beyond the appended data.");

        values = appended.IsBase64
          ? _FromBase64(appended.Bytes, (int)offset, expected, context, name)
          : _FromRaw(appended.Bytes.AsSpan((int)offset), expected, context, name);
        break;
      }
      default:
        throw new InvalidDataException($"\"{format}\" is no format of a VTK array.");
    }

    if (context.IsBigEndian)
      VolumeSamples.Swap(values, type);

    return values;
  }

  private static byte[] _Base64Bytes(string text) => Encoding.ASCII.GetBytes(text.Where(static c => !char.IsWhiteSpace(c)).ToArray());

  /// <summary>Decodes the base64 characters from <paramref name="at"/> on that hold the bytes asked for.</summary>
  private static byte[] _Decode(byte[] text, ref int at, long bytes) {
    var characters = checked((bytes + 2) / 3 * 4);
    while (at < text.Length && char.IsWhiteSpace((char)text[at]))
      ++at;
    if (characters > text.Length - at)
      throw new InvalidDataException("The base64 data is cut off.");

    var result = new byte[bytes];
    var decoded = new byte[(characters / 4) * 3];
    if (System.Buffers.Text.Base64.DecodeFromUtf8(text.AsSpan(at, (int)characters), decoded, out _, out var written) != System.Buffers.OperationStatus.Done || written < bytes)
      throw new InvalidDataException("The base64 data is broken.");

    decoded.AsSpan(0, (int)bytes).CopyTo(result);
    at += (int)characters;
    return result;
  }

  private static byte[] _FromBase64(byte[] text, int at, int expected, Context context, string name) {
    var size = context.HeaderSize;
    if (context.Compressor == VtkCompressor.None) {
      var start = at;
      var first = _Decode(text, ref start, size);
      var count = _Word(first, 0, context);
      if (count < expected)
        throw new InvalidDataException($"The array \"{name}\" holds {count} bytes of {expected}.");

      var all = _Decode(text, ref at, size + (long)expected);
      return all.AsSpan(size, expected).ToArray();
    }

    var peek = at;
    var three = _Decode(text, ref peek, 3L * size);
    var blocks = _Word(three, 0, context);
    if (blocks < 0 || blocks > expected + 1L)
      throw new InvalidDataException($"The array \"{name}\" claims {blocks} blocks.");

    var header = _Decode(text, ref at, (3 + blocks) * size);
    var sizes = _Sizes(header, blocks, context, name);
    var packed = _Decode(text, ref at, sizes.Sum());
    return _Unpack(packed, header, blocks, sizes, expected, context, name);
  }

  private static byte[] _FromRaw(ReadOnlySpan<byte> bytes, int expected, Context context, string name) {
    var size = context.HeaderSize;
    if (bytes.Length < size)
      throw new InvalidDataException($"The appended array \"{name}\" is cut off.");

    if (context.Compressor == VtkCompressor.None) {
      var count = _Word(bytes, 0, context);
      if (count < expected || bytes.Length - size < expected)
        throw new InvalidDataException($"The array \"{name}\" holds {Math.Min(count, bytes.Length - size)} bytes of {expected}.");

      return bytes.Slice(size, expected).ToArray();
    }

    var blocks = _Word(bytes, 0, context);
    if (blocks < 0 || blocks > expected + 1L || (3 + blocks) * size > bytes.Length)
      throw new InvalidDataException($"The array \"{name}\" claims {blocks} blocks.");

    var header = bytes[..(int)((3 + blocks) * size)].ToArray();
    var sizes = _Sizes(header, blocks, context, name);
    var total = sizes.Sum();
    if (total > bytes.Length - header.Length)
      throw new InvalidDataException($"The compressed blocks of \"{name}\" are cut off.");

    return _Unpack(bytes.Slice(header.Length, (int)total).ToArray(), header, blocks, sizes, expected, context, name);
  }

  private static long[] _Sizes(byte[] header, long blocks, Context context, string name) {
    var sizes = new long[blocks];
    for (var i = 0; i < blocks; ++i) {
      sizes[i] = _Word(header, (3 + i) * context.HeaderSize, context);
      if (sizes[i] < 0 || sizes[i] > int.MaxValue)
        throw new InvalidDataException($"A block of \"{name}\" claims {sizes[i]} bytes.");
    }

    if (sizes.Sum() > int.MaxValue - 64)
      throw new InvalidDataException($"The blocks of \"{name}\" are larger than this reader holds.");

    return sizes;
  }

  private static byte[] _Unpack(byte[] packed, byte[] header, long blocks, long[] sizes, int expected, Context context, string name) {
    var blockSize = _Word(header, context.HeaderSize, context);
    var last = _Word(header, 2 * context.HeaderSize, context);
    if (blockSize < 1 || last < 0 || last > blockSize)
      throw new InvalidDataException($"The blocks of \"{name}\" are {blockSize} bytes, the last {last}.");

    var total = blocks == 0 ? 0 : (blocks - 1) * blockSize + (last == 0 ? blockSize : last);
    if (total < expected)
      throw new InvalidDataException($"The array \"{name}\" holds {total} bytes of {expected}.");

    var result = new byte[expected];
    var at = 0;
    var written = 0;
    for (var i = 0; i < blocks && written < expected; ++i) {
      var length = (int)(i == blocks - 1 && last != 0 ? last : blockSize);
      var block = packed.AsSpan(at, (int)sizes[i]);
      at += (int)sizes[i];
      byte[] plain;
      try {
        plain = context.Compressor switch {
          VtkCompressor.ZLib => _Inflate(block, length),
          VtkCompressor.Lz4 => Lz4Block.Unpack(block, length),
          VtkCompressor.Lzma => XzCodec.Decompress(block, length),
          _ => throw new InvalidOperationException(),
        };
      } catch (Exception failure) when (failure is not InvalidDataException and not InvalidOperationException) {
        throw new InvalidDataException($"A block of \"{name}\" does not unpack: {failure.Message}", failure);
      }

      if (plain.Length < length)
        throw new InvalidDataException($"A block of \"{name}\" unpacks to {plain.Length} bytes of {length}.");

      var take = Math.Min(length, expected - written);
      plain.AsSpan(0, take).CopyTo(result.AsSpan(written));
      written += take;
    }

    return result;
  }

  private static byte[] _Inflate(ReadOnlySpan<byte> block, int length) {
    using var input = new MemoryStream(block.ToArray());
    using var zlib = new ZLibStream(input, CompressionMode.Decompress);
    var result = new byte[length];
    zlib.ReadAtLeast(result, length, false);
    return result;
  }

  private static long _Word(ReadOnlySpan<byte> bytes, long at, Context context) {
    var span = bytes[(int)at..];
    return context.HeaderSize == 4
      ? context.IsBigEndian ? BinaryPrimitives.ReadUInt32BigEndian(span) : BinaryPrimitives.ReadUInt32LittleEndian(span)
      : (long)Math.Min(long.MaxValue, context.IsBigEndian ? BinaryPrimitives.ReadUInt64BigEndian(span) : BinaryPrimitives.ReadUInt64LittleEndian(span));
  }

  private static int[] _Ints(string text, int count, string what) {
    var words = text.Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    if (words.Length != count)
      throw new InvalidDataException($"{what} has {words.Length} numbers, not {count}.");

    return words.Select(w => int.TryParse(w, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : throw new InvalidDataException($"{what} holds \"{w}\".")).ToArray();
  }

  private static double[] _Doubles(string text, int count, string what) {
    var words = text.Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    if (words.Length != count)
      throw new InvalidDataException($"{what} has {words.Length} numbers, not {count}.");

    return words.Select(w => VtkLegacyReader.ParseNumber(w) ?? throw new InvalidDataException($"{what} holds \"{w}\".")).ToArray();
  }
}

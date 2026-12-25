using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FileFormat.LeicaLif;

/// <summary>Reads Leica LIF containers and LOF single-image files.</summary>
public static class LeicaLifReader {

  /// <summary>The block identifier every LIF header and memory block starts with.</summary>
  internal const uint BlockMagic = 0x70;

  /// <summary>The marker byte that follows the block size and separates the fields.</summary>
  internal const byte Marker = 0x2A;

  /// <summary>The XML text of a LOF file's leading block.</summary>
  internal const string ObjectFileTag = "LMS_Object_File";

  public static LeicaLifFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Leica LIF file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static LeicaLifFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    return FromSpan(buffer.ToArray());
  }

  public static LeicaLifFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Whether the bytes start with a LIF/LOF header block: 0x70, a size, 0x2A and a UTF-16 text whose length matches the size.</summary>
  internal static bool HasSignature(ReadOnlySpan<byte> data) {
    if (data.Length < 15 || BinaryPrimitives.ReadUInt32LittleEndian(data) != BlockMagic || data[8] != Marker)
      return false;

    var size = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    var length = BinaryPrimitives.ReadUInt32LittleEndian(data[9..]);
    return length > 0 && size == 2L * length + 5 && data[13] is (byte)'<' or (byte)'L' && data[14] == 0;
  }

  public static LeicaLifFile FromSpan(ReadOnlySpan<byte> data) {
    if (!HasSignature(data))
      throw new InvalidDataException("Not a Leica LIF/LOF file: the 0x70/0x2A header block is missing.");

    var at = 13;
    var text = _Utf16(data, ref at, BinaryPrimitives.ReadUInt32LittleEndian(data[9..]));
    if (text == ObjectFileTag)
      return _ReadObjectFile(data, at);

    var root = _Parse(text);
    var version = int.TryParse((string?)root.Attribute("Version"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
    if (version is not (1 or 2))
      throw new NotSupportedException($"Leica LIF header version {version} is not 1 or 2.");

    var blocks = new Dictionary<string, (int Offset, int Size)>(StringComparer.Ordinal);
    while (at < data.Length) {
      if (data.Length - at < (version == 1 ? 18 : 22))
        throw new InvalidDataException($"Leica LIF memory block header at byte {at} is truncated.");
      if (BinaryPrimitives.ReadUInt32LittleEndian(data[at..]) != BlockMagic || data[at + 8] != Marker)
        throw new InvalidDataException($"Leica LIF memory block at byte {at} lacks its 0x70/0x2A markers.");

      at += 9;
      long size;
      if (version == 1) {
        size = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
        at += 4;
      } else {
        size = (long)BinaryPrimitives.ReadUInt64LittleEndian(data[at..]);
        at += 8;
      }

      if (data[at] != Marker)
        throw new InvalidDataException($"Leica LIF memory block at byte {at} lacks its second 0x2A marker.");
      ++at;
      var nameLength = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
      at += 4;
      var name = _Utf16(data, ref at, nameLength);
      if (size < 0 || size > data.Length - at)
        throw new InvalidDataException($"Leica LIF memory block '{name}' of {size} bytes runs past the end of the file.");

      blocks[name] = (at, (int)size);
      at += (int)size;
    }

    var images = new List<LeicaLifImage>();
    foreach (var element in root.Elements("Element"))
      _Collect(element, string.Empty, data, blocks, images);

    if (images.Count == 0)
      throw new InvalidDataException("Leica LIF file describes no image.");

    return new() { Version = version, IsObjectFile = false, Header = text, Images = images };
  }

  private static LeicaLifFile _ReadObjectFile(ReadOnlySpan<byte> data, int at) {
    // 0x2A, version, 0x2A, version; then 0x2A, a 64-bit size and the single memory block; then the XML block.
    if (data.Length - at < 19 || data[at] != Marker || data[at + 5] != Marker || data[at + 10] != Marker)
      throw new InvalidDataException("Leica LOF file has a damaged memory block header.");

    var size = (long)BinaryPrimitives.ReadUInt64LittleEndian(data[(at + 11)..]);
    at += 19;
    if (size < 0 || size > data.Length - at)
      throw new InvalidDataException($"Leica LOF memory block of {size} bytes runs past the end of the file.");

    var memory = (Offset: at, Size: (int)size);
    at += (int)size;
    if (data.Length - at < 13 || BinaryPrimitives.ReadUInt32LittleEndian(data[at..]) != BlockMagic || data[at + 8] != Marker)
      throw new InvalidDataException("Leica LOF file lacks its XML block after the memory block.");

    var length = BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 9)..]);
    at += 13;
    var text = _Utf16(data, ref at, length);

    // Older LOF files carry a bare <Data><Image> tree without the container header around it.
    if (text.StartsWith("<Data>", StringComparison.Ordinal))
      text = $"<LMSDataContainerHeader Version=\"2\"><Element Name=\"Image\">{text}</Element></LMSDataContainerHeader>";

    var root = _Parse(text);
    var element = root.Name.LocalName == "Element" ? root : root.Element("Element") ?? throw new InvalidDataException("Leica LOF XML has no Element.");
    var id = (string?)element.Element("Memory")?.Attribute("MemoryBlockID") ?? "MemBlock_0";
    var blocks = new Dictionary<string, (int Offset, int Size)>(StringComparer.Ordinal) { [id] = memory };
    var images = new List<LeicaLifImage>();
    _Collect(element, string.Empty, data, blocks, images, memory);
    if (images.Count == 0)
      throw new InvalidDataException("Leica LOF file describes no image.");

    return new() { Version = 2, IsObjectFile = true, Header = text, Images = images };
  }

  private static string _Utf16(ReadOnlySpan<byte> data, ref int at, uint characters) {
    if (characters > (data.Length - at) / 2)
      throw new InvalidDataException($"Leica LIF text of {characters} characters at byte {at} runs past the end of the file.");

    var text = Encoding.Unicode.GetString(data.Slice(at, (int)characters * 2));
    at += (int)characters * 2;
    return text;
  }

  private static XElement _Parse(string text) {
    try {
      using var reader = XmlReader.Create(new StringReader(text), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
      return XDocument.Load(reader).Root ?? throw new InvalidDataException("Leica LIF XML header is empty.");
    } catch (XmlException exception) {
      throw new InvalidDataException($"Leica LIF XML header is not well-formed: {exception.Message}", exception);
    }
  }

  private static void _Collect(XElement element, string parent, ReadOnlySpan<byte> data, Dictionary<string, (int Offset, int Size)> blocks, List<LeicaLifImage> images, (int Offset, int Size)? only = null) {
    var name = (string?)element.Attribute("Name") ?? string.Empty;
    var path = parent.Length == 0 ? name : parent + "/" + name;
    var description = element.Element("Data")?.Element("Image")?.Element("ImageDescription");
    if (description != null)
      images.Add(_Image(element, description, name, path, data, blocks, only));

    if (element.Element("Children") is { } children)
      foreach (var child in children.Elements("Element"))
        _Collect(child, path, data, blocks, images);
  }

  private static LeicaLifImage _Image(XElement element, XElement description, string name, string path, ReadOnlySpan<byte> data, Dictionary<string, (int Offset, int Size)> blocks, (int Offset, int Size)? only) {
    var channels = new List<LeicaLifChannel>();
    foreach (var channel in description.Element("Channels")?.Elements("ChannelDescription") ?? []) {
      var type = _Int(channel, "DataType");
      var resolution = _Int(channel, "Resolution");
      if (type is not (0 or 1) || resolution is < 1 or > 64 || type == 1 && resolution is not (32 or 64))
        throw new NotSupportedException($"Leica LIF channel of data type {type} with {resolution} bits is not supported.");
      channels.Add(new(type, resolution, _Long(channel, "BytesInc"), _Int(channel, "ChannelTag"), (string?)channel.Attribute("LUTName") ?? string.Empty));
    }

    var dimensions = new List<LeicaLifDimension>();
    foreach (var dimension in description.Element("Dimensions")?.Elements("DimensionDescription") ?? []) {
      var count = _Int(dimension, "NumberOfElements");
      if (count < 1)
        throw new InvalidDataException($"Leica LIF image '{path}' has a dimension of {count} elements.");
      dimensions.Add(new(_Int(dimension, "DimID"), count, _Long(dimension, "BytesInc"),
        _Double(dimension, "Origin"), _Double(dimension, "Length"), (string?)dimension.Attribute("Unit") ?? string.Empty));
    }

    if (channels.Count == 0 || dimensions.Count == 0)
      throw new InvalidDataException($"Leica LIF image '{path}' has no channels or no dimensions.");

    var id = (string?)element.Element("Memory")?.Attribute("MemoryBlockID") ?? string.Empty;
    (int Offset, int Size) block;
    if (only is { } single)
      block = single;
    else if (!blocks.TryGetValue(id, out block))
      throw new InvalidDataException($"Leica LIF image '{path}' names memory block '{id}', which the file does not have.");

    // Every sample the strides address must lie inside the block, and the block must hold at least one
    // byte per sample, so nothing derived from the description can outgrow the file.
    long last = 0, samples = 1;
    foreach (var dimension in dimensions) {
      if (dimension.BytesInc < 0 || dimension.BytesInc > block.Size)
        throw new InvalidDataException($"Leica LIF image '{path}' has a byte increment of {dimension.BytesInc} in a {block.Size}-byte block.");
      last += (dimension.Count - 1) * dimension.BytesInc;
      samples *= dimension.Count;
      if (last > block.Size || samples > block.Size)
        throw new InvalidDataException($"Leica LIF image '{path}' addresses more memory than its {block.Size}-byte block.");
    }

    var widest = 0L;
    foreach (var channel in channels) {
      if (channel.BytesInc < 0 || channel.BytesInc > block.Size)
        throw new InvalidDataException($"Leica LIF image '{path}' has a channel byte increment of {channel.BytesInc} in a {block.Size}-byte block.");
      widest = Math.Max(widest, channel.BytesInc + channel.SampleSize);
    }

    if (last + widest > block.Size)
      throw new InvalidDataException($"Leica LIF image '{path}' addresses {last + widest} bytes of its {block.Size}-byte memory block.");

    return new() {
      Name = name,
      Path = path,
      Channels = channels,
      Dimensions = dimensions,
      MemoryBlockId = id,
      Memory = data.Slice(block.Offset, block.Size).ToArray(),
    };
  }

  private static int _Int(XElement element, string name)
    => int.TryParse((string?)element.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

  private static long _Long(XElement element, string name)
    => long.TryParse((string?)element.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

  private static double _Double(XElement element, string name)
    => double.TryParse((string?)element.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
}

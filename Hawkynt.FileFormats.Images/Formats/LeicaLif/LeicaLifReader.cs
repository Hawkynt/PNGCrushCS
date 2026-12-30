using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FileFormat.LeicaLif;

/// <summary>Reads Leica LIF containers, LOF single-image files and, by <see cref="LeicaLifProject"/>, projects of many files.</summary>
public static class LeicaLifReader {

  /// <summary>The block identifier every LIF header and memory block starts with.</summary>
  internal const uint BlockMagic = 0x70;

  /// <summary>The marker byte that follows the block size and separates the fields.</summary>
  internal const byte Marker = 0x2A;

  /// <summary>The XML text of a LOF file's leading block.</summary>
  internal const string ObjectFileTag = "LMS_Object_File";

  /// <summary>How deep XML elements may lie in each other; a folder of the project takes two levels.</summary>
  private const int _DEEPEST = 256;

  /// <summary>Reads a file by its name; a project needs that, as its samples are in other files.</summary>
  public static LeicaLifFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Leica LIF file not found.", file.FullName);

    var data = File.ReadAllBytes(file.FullName);
    return LeicaLifProject.IsStart(data) ? LeicaLifProject.Read(data, name => LeicaLifProject.Load(file, name)) : FromSpan(data);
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

  /// <summary>Reads a project from the bytes of the file that is opened and those of all others, by their paths from it.</summary>
  public static LeicaLifFile FromParts(byte[] data, IReadOnlyDictionary<string, byte[]> files) {
    ArgumentNullException.ThrowIfNull(data);
    ArgumentNullException.ThrowIfNull(files);
    return LeicaLifProject.Read(data, files.GetValueOrDefault);
  }

  public static LeicaLifFile FromSpan(ReadOnlySpan<byte> data) {
    if (LeicaLifProject.IsStart(data))
      return LeicaLifProject.Read(data.ToArray(), static name => throw new InvalidDataException($"This is a part of a Leica project. Its samples are in other files, {name} is the first; it has to be opened by name."));

    if (!HasSignature(data))
      throw new InvalidDataException("Not a Leica LIF/LOF file: the 0x70/0x2A header block is missing.");

    var at = 13;
    var text = _Utf16(data, ref at, BinaryPrimitives.ReadUInt32LittleEndian(data[9..]));
    if (text == ObjectFileTag)
      return _ReadObjectFile(data, at);

    var root = Parse(text);
    var version = int.TryParse((string?)root.Attribute("Version"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
    if (version is not (1 or 2))
      throw new NotSupportedException($"Leica LIF header version {version} is not 1 or 2.");

    var all = new List<LeicaLifMemoryBlock>();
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

      all.Add(new(name, data.Slice(at, (int)size).ToArray()));
      at += (int)size;
    }

    var blocks = new Dictionary<string, byte[]>(StringComparer.Ordinal);
    foreach (var block in all)
      blocks[block.Id] = block.Data;

    var images = new List<LeicaLifImage>();
    foreach (var element in root.Elements("Element"))
      _Collect(element, string.Empty, blocks, images);

    return images.Count == 0
      ? throw new InvalidDataException("Leica LIF file describes no image.")
      : new() { Version = version, Header = text, Images = images, Blocks = all };
  }

  /// <summary>Reads the one memory block of a LOF without looking at what its XML says of it.</summary>
  internal static byte[] ReadObjectMemory(ReadOnlySpan<byte> data) {
    var at = 13;
    return HasSignature(data) && _Utf16(data, ref at, BinaryPrimitives.ReadUInt32LittleEndian(data[9..])) == ObjectFileTag
      ? _ObjectMemory(data, ref at)
      : throw new InvalidDataException("Not a Leica LOF file.");
  }

  private static byte[] _ObjectMemory(ReadOnlySpan<byte> data, ref int at) {
    // 0x2A, version, 0x2A, version; then 0x2A, a 64-bit size and the single memory block; then the XML block.
    if (data.Length - at < 19 || data[at] != Marker || data[at + 5] != Marker || data[at + 10] != Marker)
      throw new InvalidDataException("Leica LOF file has a damaged memory block header.");

    var size = (long)BinaryPrimitives.ReadUInt64LittleEndian(data[(at + 11)..]);
    at += 19;
    if (size < 0 || size > data.Length - at)
      throw new InvalidDataException($"Leica LOF memory block of {size} bytes runs past the end of the file.");

    var memory = data.Slice(at, (int)size).ToArray();
    at += (int)size;
    return memory;
  }

  private static LeicaLifFile _ReadObjectFile(ReadOnlySpan<byte> data, int at) {
    var memory = _ObjectMemory(data, ref at);
    if (data.Length - at < 13 || BinaryPrimitives.ReadUInt32LittleEndian(data[at..]) != BlockMagic || data[at + 8] != Marker)
      throw new InvalidDataException("Leica LOF file lacks its XML block after the memory block.");

    var length = BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 9)..]);
    at += 13;
    var text = _Utf16(data, ref at, length);

    // Older LOF files carry a bare <Data><Image> tree without the container header around it.
    var root = Parse(text.StartsWith("<Data>", StringComparison.Ordinal)
      ? $"<LMSDataContainerHeader Version=\"2\"><Element Name=\"Image\">{text}</Element></LMSDataContainerHeader>"
      : text);
    var element = root.Name.LocalName == "Element" ? root : root.Element("Element") ?? throw new InvalidDataException("Leica LOF XML has no Element.");
    var name = (string?)element.Attribute("Name") ?? string.Empty;
    if (Describe(element, name) is not { } image)
      throw new InvalidDataException("Leica LOF file describes no image.");

    _ = Check(image, memory.Length);
    return new() { Kind = LeicaLifKind.ObjectFile, Header = text, Images = [image.Attach(memory)] };
  }

  private static string _Utf16(ReadOnlySpan<byte> data, ref int at, uint characters) {
    if (characters > (data.Length - at) / 2)
      throw new InvalidDataException($"Leica LIF text of {characters} characters at byte {at} runs past the end of the file.");

    var text = Encoding.Unicode.GetString(data.Slice(at, (int)characters * 2));
    at += (int)characters * 2;
    return text;
  }

  /// <summary>Reads XML without anything it may refer to.</summary>
  internal static XElement Parse(string text) => _Parse(() => XmlReader.Create(new StringReader(text), _settings));

  /// <summary>Reads XML in the encoding it states.</summary>
  internal static XElement Parse(byte[] text) => _Parse(() => XmlReader.Create(new MemoryStream(text), _settings));

  private static readonly XmlReaderSettings _settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

  private static XElement _Parse(Func<XmlReader> open) {
    try {
      // Building the tree climbs to its root for every element, so the depth is limited before it is built.
      using (var scan = open())
        while (scan.Read())
          if (scan.Depth > _DEEPEST)
            throw new InvalidDataException($"Leica LIF elements lie deeper in each other than {_DEEPEST} levels.");

      using (var reader = open())
        return XDocument.Load(reader).Root ?? throw new InvalidDataException("Leica LIF XML header is empty.");
    } catch (XmlException exception) {
      throw new InvalidDataException($"Leica LIF XML header is not well-formed: {exception.Message}", exception);
    }
  }

  private static void _Collect(XElement element, string parent, Dictionary<string, byte[]> blocks, List<LeicaLifImage> images) {
    var name = (string?)element.Attribute("Name") ?? string.Empty;
    var path = parent.Length == 0 ? name : parent + "/" + name;
    if (Describe(element, path) is { } image) {
      if (!blocks.TryGetValue(image.MemoryBlockId, out var memory))
        throw new InvalidDataException($"Leica LIF image '{path}' names memory block '{image.MemoryBlockId}', which the file does not have.");

      // A recording that was stopped before its first sample leaves an image with an empty block.
      if (memory.Length > 0) {
        _ = Check(image, memory.Length);
        images.Add(image.Attach(memory));
      }
    }

    foreach (var child in element.Element("Children")?.Elements("Element") ?? [])
      _Collect(child, path, blocks, images);
  }

  /// <summary>Reads what an element says of its image, or <see langword="null"/> where it has none.</summary>
  internal static LeicaLifImage? Describe(XElement element, string path) {
    var data = element.Element("Data")?.Element("Image");
    if (data?.Element("ImageDescription") is not { } description)
      return null;

    var channels = new List<LeicaLifChannel>();
    foreach (var channel in description.Element("Channels")?.Elements("ChannelDescription") ?? []) {
      var type = _Int(channel, "DataType");
      var resolution = _Int(channel, "Resolution");
      if (type is not (0 or 1) || resolution is < 1 or > 64 || type == 1 && resolution is not (16 or 32 or 64))
        throw new NotSupportedException($"Leica LIF channel of data type {type} with {resolution} bits is not supported.");
      if (_Int(channel, "BitInc") != 0)
        throw new NotSupportedException("Leica LIF samples that do not begin with a byte are not supported.");
      channels.Add(new(type, resolution, _Long(channel, "BytesInc"), _Int(channel, "ChannelTag"), (string?)channel.Attribute("LUTName") ?? string.Empty) {
        DyeName = (string?)channel.Elements("ChannelProperty").FirstOrDefault(static p => (string?)p.Element("Key") == "DyeName")?.Element("Value") ?? string.Empty,
      });
    }

    var dimensions = new List<LeicaLifDimension>();
    foreach (var dimension in description.Element("Dimensions")?.Elements("DimensionDescription") ?? []) {
      var count = _Int(dimension, "NumberOfElements");
      if (count < 1)
        throw new InvalidDataException($"Leica LIF image '{path}' has a dimension of {count} elements.");
      if (_Int(dimension, "BitInc") != 0)
        throw new NotSupportedException("Leica LIF samples that do not begin with a byte are not supported.");
      dimensions.Add(new(_Int(dimension, "DimID"), count, _Long(dimension, "BytesInc"),
        _Double(dimension, "Origin"), _Double(dimension, "Length"), (string?)dimension.Attribute("Unit") ?? string.Empty));
    }

    if (channels.Count == 0 || dimensions.Count == 0)
      throw new InvalidDataException($"Leica LIF image '{path}' has no channels or no dimensions.");

    var own = new XElement(element);
    own.Element("Children")?.Remove();
    return new() {
      Name = (string?)element.Attribute("Name") ?? string.Empty,
      Path = path,
      Channels = channels,
      Dimensions = dimensions,
      MemoryBlockId = (string?)element.Element("Memory")?.Attribute("MemoryBlockID") ?? string.Empty,
      Description = own.ToString(SaveOptions.DisableFormatting),
      TimeStamps = _TimeStamps(data.Element("TimeStampList")),
      Tiles = [.. (data.Elements("Attachment").FirstOrDefault(static a => (string?)a.Attribute("Name") == "TileScanInfo")?.Elements("Tile") ?? [])
        .Select(static t => new LeicaLifTile(_Int(t, "FieldX"), _Int(t, "FieldY"), _Double(t, "PosX"), _Double(t, "PosY"), _Double(t, "PosZ")))],
    };
  }

  /// <summary>Reads times: an element for each up to LAS 3.0, hexadecimal numbers in one text since. They count 100 ns from the year 1601.</summary>
  private static DateTime[] _TimeStamps(XElement? list) {
    if (list == null)
      return [];

    var ticks = new List<long>();
    if (list.Element("TimeStamp") != null)
      foreach (var stamp in list.Elements("TimeStamp"))
        ticks.Add(unchecked(_Long(stamp, "HighInteger") << 32 | (uint)_Long(stamp, "LowInteger")));
    else
      foreach (var word in list.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        ticks.Add(long.TryParse(word, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number) ? number : -1);

    // One that is none would shift the meaning of all behind it.
    var last = DateTime.MaxValue.ToFileTimeUtc();
    return ticks.TrueForAll(t => t >= 0 && t <= last) ? [.. ticks.Select(DateTime.FromFileTimeUtc)] : [];
  }

  /// <summary>
  /// Checks that every sample the strides address lies inside a block of a size, and that the block holds at least one
  /// byte per sample, so nothing derived from the description can outgrow the file.
  /// </summary>
  /// <returns>How many bytes of the block are used.</returns>
  internal static long Check(LeicaLifImage image, long size) {
    var path = image.Path;
    long last = 0, samples = 1;
    foreach (var dimension in image.Dimensions) {
      if (dimension.BytesInc < 0 || dimension.BytesInc > size || dimension is { BytesInc: 0, Count: > 1 })
        throw new InvalidDataException($"Leica LIF image '{path}' has a byte increment of {dimension.BytesInc} in a {size}-byte block.");
      last += (dimension.Count - 1) * dimension.BytesInc;
      samples *= dimension.Count;
      if (last > size || samples > size)
        throw new InvalidDataException($"Leica LIF image '{path}' addresses more memory than its {size}-byte block.");
    }

    var widest = 0L;
    foreach (var channel in image.Channels) {
      if (channel.BytesInc < 0 || channel.BytesInc > size)
        throw new InvalidDataException($"Leica LIF image '{path}' has a channel byte increment of {channel.BytesInc} in a {size}-byte block.");
      widest = Math.Max(widest, channel.BytesInc + channel.SampleSize);
    }

    return last + widest <= size ? last + widest
      : throw new InvalidDataException($"Leica LIF image '{path}' addresses {last + widest} bytes of its {size}-byte memory block.");
  }

  private static int _Int(XElement element, string name)
    => int.TryParse((string?)element.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

  private static long _Long(XElement element, string name)
    => long.TryParse((string?)element.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

  private static double _Double(XElement element, string name)
    => double.TryParse((string?)element.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
}

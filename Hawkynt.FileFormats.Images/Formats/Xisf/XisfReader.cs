using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FileFormat.Xisf;

/// <summary>Reads monolithic XISF 1.0 files.</summary>
public static class XisfReader {

  /// <summary>The eight-byte signature of a monolithic XISF file.</summary>
  internal static ReadOnlySpan<byte> Signature => "XISF0100"u8;

  /// <summary>Signature, header length and the reserved word.</summary>
  internal const int PreambleSize = 16;

  public static XisfFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("XISF file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static XisfFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    return FromSpan(buffer.ToArray());
  }

  public static XisfFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static XisfFile FromSpan(ReadOnlySpan<byte> data) {
    var root = ParseHeader(data);
    var unique = _UniqueElements(root);

    var images = new List<XisfImage>();
    var unitProperties = new List<XisfProperty>();
    foreach (var element in root.Elements())
      switch (element.Name.LocalName) {
        case "Image":
          images.Add(_ReadImage(element, data, unique, isThumbnail: false));
          break;
        case "Metadata":
          foreach (var child in element.Elements())
            if (child.Name.LocalName == "Property")
              unitProperties.Add(_ReadProperty(child, data));
          break;
      }

    if (images.Count == 0)
      throw new InvalidDataException("XISF unit has no Image element.");

    return new() { Images = images, UnitProperties = unitProperties };
  }

  /// <summary>Checks the preamble and parses the XML header into its root element.</summary>
  internal static XElement ParseHeader(ReadOnlySpan<byte> data) {
    if (data.Length < PreambleSize || !data.StartsWith(Signature))
      throw new InvalidDataException("Not a monolithic XISF file: the XISF0100 signature is missing.");

    var headerLength = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
    if (headerLength < 65 || headerLength > data.Length - PreambleSize)
      throw new InvalidDataException($"XISF header length {headerLength} does not fit the {data.Length}-byte file.");

    var text = Encoding.UTF8.GetString(data.Slice(PreambleSize, (int)headerLength)).TrimEnd('\0');
    XDocument document;
    try {
      using var reader = XmlReader.Create(new StringReader(text), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
      document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    } catch (XmlException exception) {
      throw new InvalidDataException($"XISF header is not well-formed XML: {exception.Message}", exception);
    }

    var root = document.Root ?? throw new InvalidDataException("XISF header has no root element.");
    if (root.Name.LocalName != "xisf")
      throw new InvalidDataException($"XISF header root is <{root.Name.LocalName}>, not <xisf>.");
    if ((string?)root.Attribute("version") is { } version && version != "1.0")
      throw new NotSupportedException($"XISF version {version} is not supported; only 1.0 is.");

    return root;
  }

  private static Dictionary<string, XElement> _UniqueElements(XElement root) {
    var result = new Dictionary<string, XElement>(StringComparer.Ordinal);
    foreach (var element in root.Descendants())
      if ((string?)element.Attribute("uid") is { } uid)
        result.TryAdd(uid, element);
    return result;
  }

  /// <summary>The geometry, sample format and decoded size an Image element describes, without touching its data.</summary>
  internal static (int[] Dimensions, int Channels, XisfSampleFormat Format, long Length) Describe(XElement element) {
    var geometry = (string?)element.Attribute("geometry") ?? throw new InvalidDataException("XISF image has no geometry.");
    var items = geometry.Split(':');
    if (items.Length < 2)
      throw new InvalidDataException($"XISF geometry '{geometry}' needs at least one dimension and a channel count.");

    var values = new int[items.Length];
    for (var i = 0; i < items.Length; ++i)
      if (!int.TryParse(items[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]) || values[i] <= 0)
        throw new InvalidDataException($"XISF geometry '{geometry}' has an invalid item '{items[i]}'.");

    var dimensions = values.AsSpan(0, values.Length - 1).ToArray();
    if (dimensions.Length == 1)
      dimensions = [dimensions[0], 1];
    var channels = values[^1];

    var formatName = (string?)element.Attribute("sampleFormat") ?? throw new InvalidDataException("XISF image has no sampleFormat.");
    if (!Enum.TryParse<XisfSampleFormat>(formatName, false, out var format) || !Enum.IsDefined(format))
      throw new NotSupportedException($"XISF sampleFormat '{formatName}' is not one of UInt8..Complex64.");

    long length = channels;
    foreach (var d in dimensions) {
      length *= d;
      if (length > XisfDataBlock.MaximumBlockLength)
        throw new InvalidDataException($"XISF geometry '{geometry}' is too large.");
    }

    length *= XisfImage.SizeOf(format);
    if (length > XisfDataBlock.MaximumBlockLength)
      throw new InvalidDataException($"XISF geometry '{geometry}' is too large.");

    return (dimensions, channels, format, length);
  }

  internal static XisfColorSpace ColorSpaceOf(XElement element) {
    var name = (string?)element.Attribute("colorSpace") ?? "Gray";
    return name switch {
      "Gray" => XisfColorSpace.Gray,
      "RGB" => XisfColorSpace.RGB,
      "CIELab" => XisfColorSpace.CIELab,
      _ => throw new NotSupportedException($"XISF colorSpace '{name}' is not one of Gray, RGB or CIELab."),
    };
  }

  private static XisfImage _ReadImage(XElement element, ReadOnlySpan<byte> data, Dictionary<string, XElement> unique, bool isThumbnail) {
    var (dimensions, channels, format, length) = Describe(element);
    var colorSpace = ColorSpaceOf(element);
    if (colorSpace != XisfColorSpace.Gray && channels < 3)
      throw new InvalidDataException($"XISF {colorSpace} image has only {channels} channels.");

    var storage = (string?)element.Attribute("pixelStorage") switch {
      null or "Planar" => XisfPixelStorage.Planar,
      "Normal" => XisfPixelStorage.Normal,
      var other => throw new NotSupportedException($"XISF pixelStorage '{other}' is not one of Planar or Normal."),
    };

    var bigEndian = (string?)element.Attribute("byteOrder") switch {
      null or "little" => false,
      "big" => true,
      var other => throw new InvalidDataException($"XISF byteOrder '{other}' is not one of little or big."),
    };

    (double, double)? bounds = null;
    if ((string?)element.Attribute("bounds") is { } boundsText) {
      var parts = boundsText.Split(':');
      if (parts.Length != 2
          || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var lower)
          || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var upper))
        throw new InvalidDataException($"XISF bounds '{boundsText}' are malformed.");
      bounds = (lower, upper);
    } else if (format is XisfSampleFormat.Float32 or XisfSampleFormat.Float64 && !isThumbnail)
      bounds = (0, 1); // Required by the spec; PixInsight's own range when an encoder omits it.

    var samples = XisfDataBlock.Read(element, data, length, out var codec);
    if (bigEndian)
      _Swap(samples, XisfImage.WordSize(format));

    var keywords = new List<XisfFitsKeyword>();
    var properties = new List<XisfProperty>();
    byte[]? icc = null;
    XisfImage? thumbnail = null;
    foreach (var child in _Children(element, unique)) {
      switch (child.Name.LocalName) {
        case "FITSKeyword":
          keywords.Add(new((string?)child.Attribute("name") ?? string.Empty, (string?)child.Attribute("value") ?? string.Empty, (string?)child.Attribute("comment") ?? string.Empty));
          break;
        case "Property":
          properties.Add(_ReadProperty(child, data));
          break;
        case "ICCProfile":
          icc = XisfDataBlock.Read(child, data, -1, out _);
          break;
        case "Thumbnail" when !isThumbnail:
          // A thumbnail is a preview: one that cannot be read (libXISF's test.xisf points past its
          // file's end) is dropped rather than costing the image itself.
          try {
            thumbnail = _ReadImage(child, data, unique, isThumbnail: true);
          } catch (InvalidDataException) {
            thumbnail = null;
          }
          break;
      }
    }

    double? offset = null;
    if ((string?)element.Attribute("offset") is { } offsetText && double.TryParse(offsetText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedOffset))
      offset = parsedOffset;

    return new() {
      Dimensions = dimensions,
      Channels = channels,
      SampleFormat = format,
      ColorSpace = colorSpace,
      PixelStorage = storage,
      Bounds = bounds,
      ImageType = (string?)element.Attribute("imageType"),
      Id = (string?)element.Attribute("id"),
      Uuid = (string?)element.Attribute("uuid"),
      Orientation = (string?)element.Attribute("orientation"),
      Offset = offset,
      WasBigEndian = bigEndian,
      CompressionCodec = codec,
      Samples = samples,
      FitsKeywords = keywords,
      Properties = properties,
      IccProfile = icc,
      Thumbnail = thumbnail,
    };
  }

  /// <summary>An element's children, with each <c>Reference</c> replaced by the element it names.</summary>
  private static IEnumerable<XElement> _Children(XElement element, Dictionary<string, XElement> unique) {
    foreach (var child in element.Elements()) {
      if (child.Name.LocalName != "Reference") {
        yield return child;
        continue;
      }

      if ((string?)child.Attribute("ref") is { } reference && unique.TryGetValue(reference, out var target) && target.Name.LocalName != "Reference")
        yield return target;
    }
  }

  private static XisfProperty _ReadProperty(XElement element, ReadOnlySpan<byte> data) {
    var id = (string?)element.Attribute("id") ?? throw new InvalidDataException("XISF Property has no id.");
    var type = (string?)element.Attribute("type") ?? throw new InvalidDataException($"XISF Property '{id}' has no type.");
    var property = new XisfProperty(id, type) {
      Format = (string?)element.Attribute("format"),
      Comment = (string?)element.Attribute("comment"),
    };

    if (property.IsVector || property.IsMatrix) {
      var length = _Count(element, "length");
      var rows = _Count(element, "rows");
      var columns = _Count(element, "columns");
      var bytes = XisfDataBlock.Read(element, data, -1, out _);
      if ((string?)element.Attribute("byteOrder") == "big")
        _Swap(bytes, _ComponentSize(type));
      return property with { Data = bytes, Length = length, Rows = rows, Columns = columns };
    }

    if (type == "String")
      return property with {
        Value = element.Attribute("location") != null
          ? Encoding.UTF8.GetString(XisfDataBlock.Read(element, data, -1, out _))
          : element.Value,
      };

    return property with { Value = (string?)element.Attribute("value") ?? string.Empty };
  }

  private static long _Count(XElement element, string name)
    => (string?)element.Attribute(name) is { } text && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;

  /// <summary>The byte-order unit of a vector or matrix property's components.</summary>
  private static int _ComponentSize(string type) {
    var prefix = type.Replace("Vector", string.Empty, StringComparison.Ordinal).Replace("Matrix", string.Empty, StringComparison.Ordinal);
    return prefix switch {
      "ByteArray" or "I8" or "UI8" or "Byte" => 1,
      "I16" or "UI16" => 2,
      "I32" or "UI32" or "F32" or "C32" => 4,
      "I64" or "UI64" or "F64" or "C64" => 8,
      _ => 1,
    };
  }

  private static void _Swap(byte[] data, int size) {
    if (size <= 1)
      return;

    for (var i = 0; i + size <= data.Length; i += size)
      Array.Reverse(data, i, size);
  }
}

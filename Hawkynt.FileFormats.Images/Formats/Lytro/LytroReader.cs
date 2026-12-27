using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using FileFormat.CameraRaw;
using FileFormat.Core;

namespace FileFormat.Lytro;

/// <summary>Reads a Lytro light field package (<c>.lfp</c>, <c>.lfr</c>).</summary>
/// <remarks>
/// The package walk follows lfptools' <c>lfpsplitter.c</c> (ISC) and the Light Field Toolbox's
/// <c>LFReadLFP.m</c> (BSD-2-Clause); the sensor unpacking follows the toolbox's
/// <c>LFUnpackRawBuffer.m</c>. See THIRD-PARTY-NOTICE.Lytro.txt.
/// </remarks>
public static class LytroReader {

  /// <summary><c>89 'L' 'F' 'P' 0D 0A 1A 0A</c>, the package magic.</summary>
  internal static ReadOnlySpan<byte> Magic => [0x89, 0x4C, 0x46, 0x50, 0x0D, 0x0A, 0x1A, 0x0A];

  /// <summary>Magic (8), version (4), length (4).</summary>
  private const int _PACKAGE_HEADER = 16;

  /// <summary>Magic (8), version (4), length (4), name (80).</summary>
  private const int _SECTION_HEADER = 96;

  private const int _NAME_LENGTH = 80;

  /// <summary>Lytro Desktop's depth lookup tables: 20x20 floats in version 1, 330x330 (depth, then confidence) in version 2.</summary>
  private static readonly int[] _LutSizes = [20, 330];

  /// <summary>The largest sensor side accepted; the Illum, the largest Lytro sensor, is 7728x5368.</summary>
  private const int _MAX_SIDE = 16384;

  public static LytroFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Lytro file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static LytroFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static LytroFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static LytroFile FromSpan(ReadOnlySpan<byte> data) {
    var sections = ReadSections(data, lenient: false);
    var file = Interpret(sections, strict: true);
    return file;
  }

  /// <summary>Walks the package. Lenient mode (for header-only info) stops quietly at the first truncated section.</summary>
  internal static List<LytroSection> ReadSections(ReadOnlySpan<byte> data, bool lenient) {
    if (data.Length < _PACKAGE_HEADER || !data.StartsWith(Magic))
      throw new InvalidDataException("Not a Lytro light field package: the 89 'LFP' 0D 0A 1A 0A signature is missing.");

    var sections = new List<LytroSection>();
    var position = _PACKAGE_HEADER;
    while (position < data.Length) {
      if (data.Length - position < _SECTION_HEADER) {
        if (lenient || _IsZero(data[position..]))
          break;

        throw new InvalidDataException($"Lytro section header at byte {position} is truncated.");
      }

      var header = data.Slice(position, _SECTION_HEADER);
      if (header[0] != 0x89 || header[1] != (byte)'L' || header[2] != (byte)'F' || !header[4..8].SequenceEqual(Magic[4..8]))
        throw new InvalidDataException($"Lytro section at byte {position} does not start with an 89 'LF?' 0D 0A 1A 0A magic.");

      var kind = (char)header[3];
      if (kind is not ('M' or 'C'))
        throw new InvalidDataException($"Lytro section at byte {position} has unknown type 'LF{kind}'.");

      var length = BinaryPrimitives.ReadUInt32BigEndian(header[12..16]);
      var start = position + _SECTION_HEADER;
      if (length > (uint)(data.Length - start)) {
        if (lenient)
          break;

        throw new InvalidDataException($"Lytro section at byte {position} declares {length} bytes; {data.Length - start} remain.");
      }

      var name = Encoding.ASCII.GetString(header.Slice(16, _NAME_LENGTH)).TrimEnd('\0');
      sections.Add(new(kind, name, data.Slice(start, (int)length).ToArray()));

      // The payload is zero-padded to a 16-byte boundary; LFReadLFP skips any run of zero bytes, which covers both.
      position = start + (int)length;
      while (position < data.Length && data[position] == 0)
        ++position;
    }

    return sections;
  }

  private static bool _IsZero(ReadOnlySpan<byte> data) => data.IndexOfAnyExcept((byte)0) < 0;

  /// <summary>Resolves the table of contents and decodes what the package holds.</summary>
  internal static LytroFile Interpret(List<LytroSection> sections, bool strict) {
    LytroSection? toc = null;
    var byName = new Dictionary<string, LytroSection>(StringComparer.Ordinal);
    foreach (var section in sections) {
      if (section.Kind == 'M') {
        if (toc != null && strict)
          throw new InvalidDataException("Lytro package holds more than one LFM table of contents.");

        toc ??= section;
      }

      byName.TryAdd(section.Name, section);
    }

    if (toc == null)
      throw new InvalidDataException("Lytro package holds no LFM table of contents.");

    JsonElement root;
    try {
      using var document = JsonDocument.Parse(toc.Data, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
      root = document.RootElement.Clone();
    } catch (JsonException exception) {
      throw new InvalidDataException("Lytro table of contents is not valid JSON.", exception);
    }

    var references = new List<Reference>();
    _CollectReferences(root, "", null, references, 0);
    var blocks = new List<(string? Type, string Name, string? Representation, List<LytroStackImage> Images)>();
    _CollectBlocks(root, null, blocks, 0);

    string? metadataJson = null, privateJson = null;
    LytroSection? rawSection = null, whiteSection = null;
    var previews = new List<byte[]>();
    var claimed = new HashSet<string>(StringComparer.Ordinal) { toc.Name };
    var stacks = 0;

    foreach (var reference in references) {
      if (!byName.TryGetValue(reference.Name, out var section))
        continue;

      var inFrame = reference.Path.Contains("frame", StringComparison.OrdinalIgnoreCase);
      switch (reference.Key) {
        case "metadataRef" when inFrame:
          metadataJson ??= Encoding.UTF8.GetString(section.Data);
          claimed.Add(section.Name);
          continue;
        case "privateMetadataRef" when inFrame:
          privateJson ??= Encoding.UTF8.GetString(section.Data);
          claimed.Add(section.Name);
          continue;
        case "modulationDataRef" when inFrame:
          whiteSection ??= section;
          claimed.Add(section.Name);
          continue;
        case "blockOfImagesRef":
          ++stacks;
          claimed.Add(section.Name);
          continue;
        case "imageRef" when inFrame && !_IsPicture(section.Data):
          rawSection ??= section;
          claimed.Add(section.Name);
          continue;
        case "imageRef" when _IsPicture(section.Data):
          if (claimed.Add(section.Name))
            previews.Add(section.Data);
          continue;
      }

      if (reference.Representation is "h264" or "H264") {
        ++stacks;
        claimed.Add(section.Name);
      }
    }

    var stackList = new List<LytroImageStack>();
    foreach (var (type, name, representation, images) in blocks) {
      if (!byName.TryGetValue(name, out var section))
        continue;
      if (representation is not ("h264" or "H264")) {
        if (strict)
          throw new NotSupportedException($"Lytro block of images in representation '{representation}' is not supported.");
        continue;
      }
      if (images.Count == 0 || images.Count > 4096) {
        if (strict)
          throw new InvalidDataException("Lytro block of images has no usable metadataArray.");
        continue;
      }
      stackList.Add(new(type, section.Data, images));
    }

    // Frame metadata can also be inline (Illum's "metadata" object beside the refs).
    metadataJson ??= _InlineFrameMetadata(root);

    var depth = new List<LytroDepthMap>();
    // Desktop 2 names its tables: depthLut (refocus stack), depthMap and confidenceMap (-dm.lfp).
    foreach (var reference in references) {
      var role = reference.Path[(reference.Path.LastIndexOf('.') + 1)..];
      if (reference.Key != "imageRef" || role is not ("depthLut" or "depthMap" or "confidenceMap") || reference.Representation is not "raw"
          || !byName.TryGetValue(reference.Name, out var section) || claimed.Contains(section.Name))
        continue;
      if (_Table(section.Data, role) is { } table) {
        depth.Add(table);
        claimed.Add(section.Name);
      }
    }

    foreach (var section in sections) {
      if (depth.Count != 0 || claimed.Contains(section.Name) || section.Kind != 'C')
        continue;

      foreach (var side in _LutSizes)
        if (section.Data.Length == side * side * 4) {
          var values = new float[side * side];
          for (var i = 0; i < values.Length; ++i)
            values[i] = BinaryPrimitives.ReadSingleLittleEndian(section.Data.AsSpan(i * 4, 4));

          depth.Add(new(side, side, values));
          break;
        }
    }

    CameraRawSensor? sensor = null, white = null;
    string? model = null;
    if (metadataJson != null) {
      var metadata = _Parse(metadataJson, "frame metadata");
      model = _String(metadata, "camera", "model");
      if (rawSection != null)
        sensor = _Sensor(rawSection.Data, metadata, strict);

      if (whiteSection != null && sensor != null)
        white = _Sensor(whiteSection.Data, metadata, strict: false);
    } else if (rawSection != null && strict)
      throw new InvalidDataException("Lytro raw frame has no frame metadata to give its size and packing.");

    if (strict && sensor == null && previews.Count == 0 && depth.Count == 0 && stackList.Count == 0)
      throw new NotSupportedException("Lytro package holds no raw frame, preview, depth map or image stack.");

    return new() {
      Sections = sections,
      TableOfContents = Encoding.UTF8.GetString(toc.Data),
      Metadata = metadataJson,
      PrivateMetadata = privateJson,
      CameraModel = model,
      Sensor = sensor,
      WhiteImage = white,
      Previews = previews,
      DepthMaps = depth,
      H264StackCount = stacks,
      Stacks = stackList,
    };
  }

  /// <summary>
  /// Every <c>blockOfImages</c> object (Lytro Desktop 2, <c>-stk.lfp</c>): its <c>blockOfImagesRef</c>,
  /// <c>representation</c> and one <c>metadataArray</c> entry per picture, under the <c>type</c> of the
  /// acceleration entry it belongs to.
  /// </summary>
  private static void _CollectBlocks(JsonElement element, string? type, List<(string?, string, string?, List<LytroStackImage>)> result, int depth) {
    if (depth > 64)
      return;
    switch (element.ValueKind) {
      case JsonValueKind.Object:
        if (element.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String)
          type = t.GetString();
        if (element.TryGetProperty("blockOfImagesRef", out var reference) && reference.ValueKind == JsonValueKind.String) {
          var representation = element.TryGetProperty("representation", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
          var images = new List<LytroStackImage>();
          if (element.TryGetProperty("metadataArray", out var array) && array.ValueKind == JsonValueKind.Array)
            foreach (var item in array.EnumerateArray()) {
              if (item.ValueKind != JsonValueKind.Object)
                continue;
              double? Number(JsonElement o, string name) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
              var coord = item.TryGetProperty("coord", out var c) ? c : default;
              images.Add(new((int)(Number(item, "width") ?? 0), (int)(Number(item, "height") ?? 0), Number(item, "lambda"), Number(coord, "x"), Number(coord, "y")));
            }
          result.Add((type, reference.GetString()!, representation, images));
          return;
        }
        foreach (var property in element.EnumerateObject())
          _CollectBlocks(property.Value, type, result, depth + 1);
        break;
      case JsonValueKind.Array:
        foreach (var item in element.EnumerateArray())
          _CollectBlocks(item, type, result, depth + 1);
        break;
    }
  }

  /// <summary>
  /// Decodes an H.264 Annex B block of images into its pictures in output order. Access units are
  /// cut at an access unit delimiter, a parameter set or SEI after a slice, or a slice whose
  /// <c>first_mb_in_slice</c> is 0 after a slice (H.264 §7.4.1.2.3).
  /// </summary>
  internal static List<RawImage> DecodeStack(byte[] stream) {
    var decoder = new FileFormat.Codecs.H264.H264StreamDecoder();
    var frames = new List<RawImage>();
    var unit = new List<FileFormat.Codecs.H264.H264NalUnit>();
    var hasSlice = false;
    void Finish() {
      if (unit.Count != 0)
        decoder.DecodeAccessUnit(unit.ToArray());
      unit.Clear();
      hasSlice = false;
      while (decoder.TryTakeFrame(out var frame))
        frames.Add(frame);
    }
    foreach (var nal in FileFormat.Codecs.H264.H264NalReader.SplitAnnexB(stream)) {
      var slice = nal.Type is FileFormat.Codecs.H264.H264NalUnitType.IdrSlice or FileFormat.Codecs.H264.H264NalUnitType.NonIdrSlice;
      var starts = nal.Type is FileFormat.Codecs.H264.H264NalUnitType.AccessUnitDelimiter or FileFormat.Codecs.H264.H264NalUnitType.SequenceParameterSet
        or FileFormat.Codecs.H264.H264NalUnitType.PictureParameterSet or FileFormat.Codecs.H264.H264NalUnitType.SupplementalEnhancementInformation
        || slice && nal.Payload.Length != 0 && (nal.Payload[0] & 0x80) != 0;
      if (starts && hasSlice)
        Finish();
      unit.Add(nal);
      hasSlice |= slice;
    }
    Finish();
    decoder.Flush();
    while (decoder.TryTakeFrame(out var frame))
      frames.Add(frame);
    return frames;
  }

  /// <summary>A square little-endian float table of one of the sizes Lytro Desktop writes.</summary>
  private static LytroDepthMap? _Table(byte[] data, string? role) {
    foreach (var side in _LutSizes)
      if (data.Length == side * side * 4) {
        var values = new float[side * side];
        for (var i = 0; i < values.Length; ++i)
          values[i] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(i * 4, 4));
        return new(side, side, values, role);
      }
    return null;
  }

  private static ReadOnlySpan<byte> _JpegMagic => [0xFF, 0xD8, 0xFF];
  private static ReadOnlySpan<byte> _PngMagic => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

  private static bool _IsPicture(byte[] data) => data.AsSpan().StartsWith(_JpegMagic) || data.AsSpan().StartsWith(_PngMagic);

  private readonly record struct Reference(string Key, string Name, string Path, string? Representation);

  /// <summary>Every <c>…Ref</c> string naming a <c>sha1-</c> section, with the JSON path it sits under.</summary>
  private static void _CollectReferences(JsonElement element, string path, string? representation, List<Reference> result, int depth) {
    if (depth > 64)
      return;

    switch (element.ValueKind) {
      case JsonValueKind.Object: {
        var localRepresentation = element.TryGetProperty("representation", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : representation;
        foreach (var property in element.EnumerateObject()) {
          if (property.Value.ValueKind == JsonValueKind.String
              && property.Name.EndsWith("Ref", StringComparison.Ordinal)
              && property.Value.GetString() is { } name
              && name.StartsWith("sha1-", StringComparison.Ordinal))
            result.Add(new(property.Name, name, path, localRepresentation));
          else
            _CollectReferences(property.Value, path + "." + property.Name, localRepresentation, result, depth + 1);
        }

        break;
      }
      case JsonValueKind.Array:
        foreach (var item in element.EnumerateArray())
          _CollectReferences(item, path, representation, result, depth + 1);
        break;
    }
  }

  private static string? _InlineFrameMetadata(JsonElement root) {
    foreach (var framesName in new[] { "frames", "frameArray" })
      if (_Find(root, framesName) is { ValueKind: JsonValueKind.Array } frames)
        foreach (var entry in frames.EnumerateArray())
          if (entry.TryGetProperty("frame", out var frame) && frame.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object)
            return metadata.GetRawText();

    return null;
  }

  private static JsonElement? _Find(JsonElement element, string name) {
    if (element.ValueKind != JsonValueKind.Object)
      return null;

    if (element.TryGetProperty(name, out var direct))
      return direct;

    foreach (var property in element.EnumerateObject())
      if (_Find(property.Value, name) is { } found)
        return found;

    return null;
  }

  private static JsonElement _Parse(string json, string what) {
    try {
      using var document = JsonDocument.Parse(json, new() { AllowTrailingCommas = true });
      return document.RootElement.Clone();
    } catch (JsonException exception) {
      throw new InvalidDataException($"Lytro {what} is not valid JSON.", exception);
    }
  }

  private static string? _String(JsonElement root, params string[] path) {
    var current = root;
    foreach (var step in path)
      if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(step, out current))
        return null;

    return current.ValueKind == JsonValueKind.String ? current.GetString() : null;
  }

  /// <summary>The value of <paramref name="name"/> inside <c>image</c>, inside <c>image.rawDetails</c>, or anywhere else.</summary>
  private static JsonElement? _ImageProperty(JsonElement metadata, string name) {
    if (metadata.TryGetProperty("image", out var image) && image.ValueKind == JsonValueKind.Object) {
      if (image.TryGetProperty(name, out var direct))
        return direct;

      if (image.TryGetProperty("rawDetails", out var raw) && raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty(name, out var nested))
        return nested;
    }

    return _Find(metadata, name);
  }

  private static int _Int(JsonElement? element, string name, int fallback) {
    if (element is not { ValueKind: JsonValueKind.Object } value || !value.TryGetProperty(name, out var property))
      return fallback;

    return property.ValueKind == JsonValueKind.Number && property.TryGetDouble(out var number) && number is >= int.MinValue and <= int.MaxValue
      ? (int)number
      : fallback;
  }

  private static float? _Float(JsonElement? element, string name)
    => element is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number
      ? (float)p.GetDouble()
      : null;

  /// <summary>Unpacks the raw frame as the frame metadata describes it; refuses packings no Lytro camera wrote.</summary>
  private static CameraRawSensor? _Sensor(byte[] data, JsonElement metadata, bool strict) {
    var image = metadata.TryGetProperty("image", out var i) ? i : (JsonElement?)null;
    var width = _Int(image, "width", 0);
    var height = _Int(image, "height", 0);
    if (width is < 1 or > _MAX_SIDE || height is < 1 or > _MAX_SIDE)
      return strict ? throw new InvalidDataException($"Lytro raw frame size {width}x{height} is out of range.") : null;

    var packing = _ImageProperty(metadata, "pixelPacking");
    var bits = _Int(packing, "bitsPerPixel", 0);
    var endianness = packing is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("endianness", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
    var pixels = (long)width * height;
    var needed = (pixels * bits + 7) / 8;
    var codec = (bits, endianness) switch {
      (8, _) => "Lytro 8-bit",
      (10, "little") => "Lytro 10-bit packed (little)",
      (12, "big") => "Lytro 12-bit packed (big)",
      (16, "little") => "Lytro 16-bit (little)",
      (16, "big") => "Lytro 16-bit (big)",
      _ => null,
    };

    if (codec == null)
      return strict ? throw new NotSupportedException($"Lytro raw packing of {bits} bits, {endianness ?? "unstated"} endian, is not supported.") : null;

    if ((bits == 10 && pixels % 4 != 0) || (bits == 12 && pixels % 2 != 0))
      return strict ? throw new NotSupportedException($"Lytro {bits}-bit packing needs whole sample groups; {width}x{height} leaves a partial one.") : null;

    if (needed > data.Length)
      return strict ? throw new InvalidDataException($"Lytro raw frame needs {needed} bytes for {width}x{height} at {bits} bits; the section holds {data.Length}.") : null;

    var samples = new ushort[pixels];
    Unpack(data, samples, bits, endianness == "big");

    var format = _ImageProperty(metadata, "pixelFormat");
    var black = format is { ValueKind: JsonValueKind.Object } f && f.TryGetProperty("black", out var b) ? b : (JsonElement?)null;
    var white = format is { ValueKind: JsonValueKind.Object } g && g.TryGetProperty("white", out var w) ? w : (JsonElement?)null;
    var mosaic = _ImageProperty(metadata, "mosaic");
    var upperLeft = mosaic is { ValueKind: JsonValueKind.Object } m && m.TryGetProperty("upperLeftPixel", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
    var pattern = _Pattern(upperLeft, out var cellNames);
    var balance = _ImageProperty(metadata, "whiteBalanceGain");
    var maximum = (1 << Math.Min(bits, 16)) - 1;

    return new() {
      Width = width,
      Height = height,
      Samples = samples,
      BitsPerSample = bits,
      CfaWidth = 2,
      CfaHeight = 2,
      CfaPattern = pattern,
      BlackLevels = [
        _Int(black, cellNames[0], 0), _Int(black, cellNames[1], 0),
        _Int(black, cellNames[2], 0), _Int(black, cellNames[3], 0),
      ],
      WhiteLevel = Math.Clamp(_Int(white, "gr", maximum), 1, 65535),
      WhiteBalance = _Float(balance, "r") is { } red && _Float(balance, "gr") is { } green && _Float(balance, "b") is { } blue
        ? [red, green, blue]
        : null,
      Codec = codec,
    };
  }

  /// <summary>The 2x2 cell for the <c>"r,gr:gb,b"</c> tile starting at <paramref name="upperLeft"/>, with the metadata name of each position.</summary>
  private static byte[] _Pattern(string? upperLeft, out string[] names) {
    (names, var pattern) = upperLeft switch {
      "gr" => (new[] { "gr", "r", "b", "gb" }, new byte[] { 1, 0, 2, 1 }),
      "gb" => (new[] { "gb", "b", "r", "gr" }, new byte[] { 1, 2, 0, 1 }),
      "b" => (new[] { "b", "gb", "gr", "r" }, new byte[] { 2, 1, 1, 0 }),
      _ => (new[] { "r", "gr", "gb", "b" }, new byte[] { 0, 1, 1, 2 }),
    };
    return pattern;
  }

  /// <summary>Unpacks the sensor buffer, row-major (LFUnpackRawBuffer.m).</summary>
  internal static void Unpack(ReadOnlySpan<byte> data, Span<ushort> samples, int bits, bool bigEndian) {
    switch (bits) {
      case 8:
        for (var i = 0; i < samples.Length; ++i)
          samples[i] = data[i];
        break;
      case 16:
        for (var i = 0; i < samples.Length; ++i)
          samples[i] = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data[(2 * i)..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[(2 * i)..]);
        break;
      case 12:
        // Two samples in three bytes, most significant first.
        for (var i = 0; i < samples.Length; i += 2) {
          var at = i / 2 * 3;
          samples[i] = (ushort)(data[at] << 4 | data[at + 1] >> 4);
          samples[i + 1] = (ushort)((data[at + 1] & 0x0F) << 8 | data[at + 2]);
        }
        break;
      case 10:
        // Four high bytes, then one byte holding the four 2-bit remainders, the first sample's lowest.
        for (var i = 0; i < samples.Length; i += 4) {
          var at = i / 4 * 5;
          var low = data[at + 4];
          for (var k = 0; k < 4; ++k)
            samples[i + k] = (ushort)(data[at + k] << 2 | (low >> (2 * k)) & 3);
        }
        break;
      default:
        throw new NotSupportedException($"Lytro raw packing of {bits} bits is not supported.");
    }
  }
}

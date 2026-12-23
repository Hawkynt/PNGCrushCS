using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.AmiraMesh;

/// <summary>Reads the uniform lattice of an AmiraMesh/Avizo <c>.am</c> file.</summary>
public static class AmiraMeshReader {

  /// <summary>The largest buffer the reader hands out, which is also the largest .NET byte array.</summary>
  private static readonly long _MaxBytes = Array.MaxLength;

  /// <summary>The highest expansion a deflate stream reaches (RFC 1951: one 258-byte match per bit pair, about 1032:1).</summary>
  private const long _MAX_DEFLATE_RATIO = 1032;

  public static AmiraMeshFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("AmiraMesh file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static AmiraMeshFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static AmiraMeshFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static AmiraMeshFile FromSpan(ReadOnlySpan<byte> data) {
    var header = AmiraMeshHeader.Parse(data);
    var (field, width, height, depth, type) = Describe(header);
    if (header.DataStart < 0)
      throw new InvalidDataException("AmiraMesh header is not followed by a data section.");

    var blockStart = _FindBlock(data, header, field.Index);
    var count = checked((long)width * height * depth * field.Components);
    var byteCount = checked(count * field.ComponentSize);
    if (byteCount > _MaxBytes)
      throw new NotSupportedException($"AmiraMesh lattice of {byteCount} bytes exceeds the supported in-memory size.");

    var payload = data[blockStart..];
    var samples = header.Encoding == AmiraMeshEncoding.Ascii
      ? _DecodeAscii(payload, type, count, field.ComponentSize)
      : _DecodeBinary(payload, field, byteCount, header.Encoding == AmiraMeshEncoding.BinaryBigEndian);

    return new() {
      Width = width,
      Height = height,
      Depth = depth,
      DataType = type,
      Components = field.Components,
      Encoding = header.Encoding,
      Compression = _CompressionOf(field),
      FieldName = field.Name,
      BoundingBox = _BoundingBox(header),
      Materials = _Materials(header),
      PixelData = samples,
    };
  }

  /// <summary>Picks the lattice and its first data field, refusing everything that is not a uniform image lattice by name.</summary>
  internal static (AmiraMeshDataDefinition Field, int Width, int Height, int Depth, AmiraMeshDataType Type) Describe(AmiraMeshHeader header) {
    if (header.IsHxSurface)
      throw new NotSupportedException("AmiraMesh <hxsurface> files hold a triangulated surface, not an image lattice.");

    if (!header.Locations.TryGetValue("Lattice", out var sizes)) {
      var keys = header.Locations.Keys;
      var names = string.Join(", ", keys.Take(5)) + (keys.Count > 5 ? $" and {keys.Count - 5} more" : "");
      throw new NotSupportedException($"AmiraMesh file has no 'Lattice' location (it defines {(names.Length == 0 ? "nothing" : names)}); only lattices are images.");
    }

    if (sizes.Length is < 2 or > 3)
      throw new NotSupportedException($"AmiraMesh lattice has {sizes.Length} dimensions; only 2-D images and 3-D volumes are supported.");

    foreach (var size in sizes)
      if (size is < 1 or > int.MaxValue)
        throw new InvalidDataException($"AmiraMesh lattice dimension {size} is out of range.");

    var coordType = _FindParameter(header, "CoordType")?.Unquoted;
    if (coordType != null && !string.Equals(coordType, "uniform", StringComparison.OrdinalIgnoreCase))
      throw new NotSupportedException($"AmiraMesh lattice with CoordType \"{coordType}\" is not supported; only \"uniform\" lattices map to an image.");

    AmiraMeshDataDefinition? field = null;
    foreach (var definition in header.Data)
      if (definition.Location == "Lattice" && definition.Name != "Coordinates") {
        field = definition;
        break;
      }

    if (field == null)
      throw new InvalidDataException("AmiraMesh lattice has no data field.");

    if (AmiraMeshHeader.TypeOf(field.TypeName) is not { } type)
      throw new NotSupportedException($"AmiraMesh lattice sample type '{field.TypeName}' is not supported.");

    if (field.CompressionName != null && _CompressionOf(field) == AmiraMeshCompression.None)
      throw new NotSupportedException($"AmiraMesh section encoding '{field.CompressionName}' is not supported; only HxByteRLE and HxZip are.");

    if (field.CompressionName != null && header.Encoding == AmiraMeshEncoding.Ascii)
      throw new InvalidDataException("AmiraMesh ASCII file carries a compressed section.");

    if (field.Components > 64)
      throw new NotSupportedException($"AmiraMesh lattice with {field.Components} components per voxel is not supported.");

    return (field, (int)sizes[0], (int)sizes[1], sizes.Length == 3 ? (int)sizes[2] : 1, type);
  }

  private static AmiraMeshCompression _CompressionOf(AmiraMeshDataDefinition field) => field.CompressionName switch {
    "HxByteRLE" => AmiraMeshCompression.HxByteRle,
    "HxZip" => AmiraMeshCompression.HxZip,
    _ => AmiraMeshCompression.None,
  };

  /// <summary>Walks the data sections from the first <c>@n</c> line and returns the offset just past the target's <c>@n</c> line.</summary>
  /// <remarks>
  /// Sections are located by their label, not by their order. A binary section whose length the
  /// header implies is stepped over by that length, which binary data cannot fool; anything else
  /// (ASCII sections, unknown sections) is stepped over by searching for the next <c>@n</c> line.
  /// </remarks>
  private static int _FindBlock(ReadOnlySpan<byte> data, AmiraMeshHeader header, int target) {
    var position = header.DataStart;
    while (true) {
      if (position >= data.Length || data[position] != (byte)'@')
        throw new InvalidDataException($"AmiraMesh data section @{target} not found.");

      var digits = position + 1;
      var index = 0L;
      while (digits < data.Length && data[digits] is >= (byte)'0' and <= (byte)'9') {
        index = Math.Min(index * 10 + (data[digits] - '0'), int.MaxValue);
        ++digits;
      }

      if (digits < data.Length && data[digits] == (byte)'\r')
        ++digits;

      if (digits >= data.Length || data[digits] != (byte)'\n')
        throw new InvalidDataException($"AmiraMesh data section @{target} not found.");

      var start = digits + 1;
      if (index == target)
        return start;

      var length = _SectionLength(header, (int)index);
      if (length >= 0 && length <= data.Length - start) {
        var next = start + (int)length;
        while (next < data.Length && data[next] is (byte)'\n' or (byte)'\r')
          ++next;

        if (next < data.Length && data[next] == (byte)'@') {
          position = next;
          continue;
        }
      }

      var following = AmiraMeshHeader.FindDataStart(data[start..]);
      if (following < 0)
        throw new InvalidDataException($"AmiraMesh data section @{target} not found.");

      // FindDataStart looks for "\n@", so a section that starts with "@" right at start is not found again.
      position = start + following;
    }
  }

  /// <summary>The stored byte length of a binary section, or -1 when the header does not say.</summary>
  private static long _SectionLength(AmiraMeshHeader header, int index) {
    if (header.Encoding == AmiraMeshEncoding.Ascii)
      return -1;

    foreach (var definition in header.Data) {
      if (definition.Index != index)
        continue;

      if (definition.CompressionName != null)
        return definition.CompressedLength;

      if (definition.ComponentSize == 0 || !header.Locations.TryGetValue(definition.Location, out var sizes))
        return -1;

      var total = (long)definition.Components * definition.ComponentSize;
      foreach (var size in sizes) {
        if (size < 0 || (size > 0 && total > long.MaxValue / size))
          return -1;
        total *= size;
      }

      return total;
    }

    return -1;
  }

  private static byte[] _DecodeBinary(ReadOnlySpan<byte> payload, AmiraMeshDataDefinition field, long byteCount, bool bigEndian) {
    byte[] samples;
    switch (_CompressionOf(field)) {
      case AmiraMeshCompression.HxByteRle: {
        var compressed = _CompressedSection(payload, field);
        if (byteCount > AmiraMeshByteRle.MaxDecodedLength(compressed.Length))
          throw new InvalidDataException($"AmiraMesh HxByteRLE section of {compressed.Length} bytes cannot hold a {byteCount}-byte lattice.");

        samples = new byte[byteCount];
        AmiraMeshByteRle.Decode(compressed, samples);
        break;
      }
      case AmiraMeshCompression.HxZip: {
        var compressed = _CompressedSection(payload, field);
        if (byteCount > (compressed.Length + 64L) * _MAX_DEFLATE_RATIO)
          throw new InvalidDataException($"AmiraMesh HxZip section of {compressed.Length} bytes cannot hold a {byteCount}-byte lattice.");

        samples = _Inflate(compressed, byteCount);
        break;
      }
      default:
        if (byteCount > payload.Length)
          throw new InvalidDataException($"AmiraMesh data section holds {payload.Length} bytes; the lattice needs {byteCount}.");

        samples = payload[..(int)byteCount].ToArray();
        break;
    }

    if (bigEndian)
      _Reverse(samples, field.ComponentSize);

    return samples;
  }

  private static ReadOnlySpan<byte> _CompressedSection(ReadOnlySpan<byte> payload, AmiraMeshDataDefinition field) {
    if (field.CompressedLength < 0 || field.CompressedLength > payload.Length)
      throw new InvalidDataException($"AmiraMesh {field.CompressionName} section declares {field.CompressedLength} bytes; {payload.Length} remain.");

    return payload[..(int)field.CompressedLength];
  }

  /// <summary>Inflates a zlib stream into exactly <paramref name="byteCount"/> bytes, growing the buffer only as data actually arrives.</summary>
  private static byte[] _Inflate(ReadOnlySpan<byte> compressed, long byteCount) {
    using var input = new MemoryStream(compressed.ToArray(), false);
    using var zlib = new ZLibStream(input, CompressionMode.Decompress);
    using var output = new MemoryStream((int)Math.Min(byteCount, 1 << 20));
    var buffer = new byte[81920];
    try {
      int read;
      while (output.Length < byteCount && (read = zlib.Read(buffer, 0, (int)Math.Min(buffer.Length, byteCount - output.Length))) > 0)
        output.Write(buffer, 0, read);
    } catch (InvalidDataException exception) {
      throw new InvalidDataException("AmiraMesh HxZip section is not a valid zlib stream.", exception);
    }

    if (output.Length < byteCount)
      throw new InvalidDataException($"AmiraMesh HxZip section inflates to {output.Length} bytes; the lattice needs {byteCount}.");

    return output.ToArray();
  }

  private static void _Reverse(byte[] samples, int size) {
    if (size <= 1)
      return;

    for (var i = 0; i + size <= samples.Length; i += size)
      samples.AsSpan(i, size).Reverse();
  }

  /// <summary>Parses whitespace-separated numbers into little-endian samples.</summary>
  private static byte[] _DecodeAscii(ReadOnlySpan<byte> payload, AmiraMeshDataType type, long count, int size) {
    // Every number takes at least one digit and one separator, which bounds the count before allocating.
    if (count > (payload.Length + 1L) / 2)
      throw new InvalidDataException($"AmiraMesh ASCII section of {payload.Length} bytes cannot hold {count} values.");

    var samples = new byte[count * size];
    var position = 0;
    for (var i = 0L; i < count; ++i) {
      while (position < payload.Length && payload[position] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)',')
        ++position;

      var start = position;
      while (position < payload.Length && payload[position] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)','))
        ++position;

      if (start == position || payload[start] == (byte)'@')
        throw new InvalidDataException($"AmiraMesh ASCII section ends after {i} of {count} values.");

      _WriteSample(samples.AsSpan((int)(i * size), size), type, payload[start..position]);
    }

    return samples;
  }

  private static void _WriteSample(Span<byte> target, AmiraMeshDataType type, ReadOnlySpan<byte> token) {
    if (type is AmiraMeshDataType.Float or AmiraMeshDataType.Double) {
      if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var real))
        throw new InvalidDataException($"AmiraMesh ASCII value '{System.Text.Encoding.Latin1.GetString(token)}' is not a number.");

      if (type == AmiraMeshDataType.Float)
        BinaryPrimitives.WriteSingleLittleEndian(target, (float)real);
      else
        BinaryPrimitives.WriteDoubleLittleEndian(target, real);

      return;
    }

    if (!long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)) {
      if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) || double.IsNaN(real))
        throw new InvalidDataException($"AmiraMesh ASCII value '{System.Text.Encoding.Latin1.GetString(token)}' is not a number.");

      value = (long)Math.Round(Math.Clamp(real, long.MinValue, long.MaxValue));
    }

    switch (type) {
      case AmiraMeshDataType.Byte: target[0] = (byte)Math.Clamp(value, sbyte.MinValue, byte.MaxValue); break;
      case AmiraMeshDataType.Short: BinaryPrimitives.WriteInt16LittleEndian(target, (short)Math.Clamp(value, short.MinValue, short.MaxValue)); break;
      case AmiraMeshDataType.UShort: BinaryPrimitives.WriteUInt16LittleEndian(target, (ushort)Math.Clamp(value, short.MinValue, ushort.MaxValue)); break;
      case AmiraMeshDataType.Int: BinaryPrimitives.WriteInt32LittleEndian(target, (int)Math.Clamp(value, int.MinValue, int.MaxValue)); break;
      default: BinaryPrimitives.WriteUInt32LittleEndian(target, (uint)Math.Clamp(value, int.MinValue, uint.MaxValue)); break;
    }
  }

  private static AmiraMeshParameter? _FindParameter(AmiraMeshHeader header, string name) {
    foreach (var parameter in header.Parameters)
      if (string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase))
        return parameter;

    return null;
  }

  private static double[]? _BoundingBox(AmiraMeshHeader header) {
    var value = _FindParameter(header, "BoundingBox")?.Unquoted;
    if (value == null)
      return null;

    var parts = value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
    if (parts.Length != 6)
      return null;

    var result = new double[6];
    for (var i = 0; i < 6; ++i)
      if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]))
        return null;

    return result;
  }

  /// <summary>The <c>Materials</c> table: each child is a material, its label is its <c>Id</c> or, without one, its position.</summary>
  private static IReadOnlyList<AmiraMeshMaterial> _Materials(AmiraMeshHeader header) {
    if (_FindParameter(header, "Materials") is not { Children.Count: > 0 } materials)
      return [];

    var result = new List<AmiraMeshMaterial>(materials.Children.Count);
    for (var i = 0; i < materials.Children.Count; ++i) {
      var entry = materials.Children[i];
      var id = int.TryParse(entry.Find("Id")?.Unquoted, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var explicitId) ? explicitId : i;
      float? r = null, g = null, b = null;
      if (entry.Find("Color")?.Unquoted is { } color) {
        var parts = color.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3
            && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var red)
            && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var green)
            && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var blue))
          (r, g, b) = (red, green, blue);
      }

      result.Add(new(entry.Name, id, r, g, b));
    }

    return result;
  }
}

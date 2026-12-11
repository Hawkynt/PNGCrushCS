using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Decodes the sensor data of Panasonic RW2/RWL/RAW files.</summary>
/// <remarks>
/// All three are a little-endian TIFF with the magic number 0x55 instead of 42, whose first directory
/// holds Panasonic's own tags: the sensor size (0x02, 0x03), its borders (0x04–0x07), the filter
/// pattern (0x09), the bit depth (0x0A), the linearity limits (0x0E–0x10), the black levels
/// (0x1C–0x1E), the white balance (0x24–0x26), the encoding (RawFormat, 0x2D), the camera's crop
/// (0x2F–0x32) and the strip, at 0x118 in RW2 files and at StripOffsets in the old .RAW ones.
/// <para/>
/// Sourcing: rung 1. The tag meanings and the choice of decoder follow LibRaw's tiff.cpp, identify.cpp
/// and open.cpp (LGPL-2.1), the decoders are converted from LibRaw as their own remarks say.
/// </remarks>
internal static class Rw2SensorDecoder {

  /// <summary>The most samples a sensor may state, so a corrupt header cannot ask for gigabytes.</summary>
  private const long _MaxSamples = 1L << 28;

  /// <summary>Whether the bytes are a Panasonic or Leica RW2/RWL/RAW (TIFF variant IIU).</summary>
  internal static bool Claims(ReadOnlySpan<byte> data)
    => data.Length >= 8 && data[0] == (byte)'I' && data[1] == (byte)'I' && data[2] == 0x55 && data[3] == 0;

  /// <summary>Everything about the sensor except its samples, which are left empty.</summary>
  /// <exception cref="InvalidDataException">The file is truncated or states an impossible geometry.</exception>
  internal static CameraRawSensor ReadHeader(byte[] data) => _Sensor(_ReadHeader(data), []);

  /// <summary>The sensor with its samples decoded.</summary>
  /// <exception cref="InvalidDataException">The file is truncated, corrupt, or states an impossible geometry.</exception>
  /// <exception cref="NotSupportedException">The file uses an encoding not decoded here.</exception>
  internal static CameraRawSensor Decode(byte[] data) {
    var header = _ReadHeader(data);
    int width = header.Width, height = header.Height, bits = header.Bits, offset = header.DataOffset;
    var samples = header.Encoding switch {
      Rw2Encoding.V4 => PanasonicV4Decompressor.DecodeV4(data, offset, header.Split, width, height),
      Rw2Encoding.V5 => PanasonicV4Decompressor.DecodeV5(data, offset, header.Split, width, height, bits),
      Rw2Encoding.V6 => PanasonicV6Decompressor.Decode(data, offset, width, height, bits),
      Rw2Encoding.V7 => PanasonicV7Decompressor.Decode(data, offset, width, height, bits),
      Rw2Encoding.V8 => PanasonicV8Decompressor.Decode(data, header.V8!, width, height),
      Rw2Encoding.Unpacked => PanasonicLegacyDecompressor.DecodeUnpacked(data, offset, width, height),
      Rw2Encoding.Packed => PanasonicLegacyDecompressor.DecodePacked(data, offset, width, height),
      _ => throw new NotSupportedException($"Panasonic RawFormat {header.RawFormat} is not an encoding decoded here; RawFormat 1 to 8 and the old uncompressed .RAW layouts are."),
    };
    return _Sensor(header, samples);
  }

  private enum Rw2Encoding { Unknown, V4, V5, V6, V7, V8, Unpacked, Packed }

  private sealed record Rw2Header(
    int Width,
    int Height,
    int Bits,
    int RawFormat,
    Rw2Encoding Encoding,
    int DataOffset,
    int Split,
    PanasonicV8Parameters? V8,
    byte[] Pattern,
    int[] Black,
    int White,
    float[]? Balance,
    (int Left, int Top, int Width, int Height) Crop);

  private static CameraRawSensor _Sensor(Rw2Header header, ushort[] samples) => new() {
    Width = header.Width,
    Height = header.Height,
    Samples = samples,
    BitsPerSample = header.Bits,
    CfaWidth = 2,
    CfaHeight = 2,
    CfaPattern = header.Pattern,
    BlackLevels = header.Black,
    WhiteLevel = header.White,
    WhiteBalance = header.Balance,
    CropLeft = header.Crop.Left,
    CropTop = header.Crop.Top,
    CropWidth = header.Crop.Width,
    CropHeight = header.Crop.Height,
    Codec = header.Encoding switch {
      Rw2Encoding.V4 => $"Panasonic v4 {header.Bits}-bit",
      Rw2Encoding.V5 => $"Panasonic v5 {header.Bits}-bit",
      Rw2Encoding.V6 => $"Panasonic v6 {header.Bits}-bit",
      Rw2Encoding.V7 => $"Panasonic v7 {header.Bits}-bit",
      Rw2Encoding.V8 => $"Panasonic v8 {header.Bits}-bit",
      Rw2Encoding.Unpacked => "Panasonic unpacked 12-bit",
      Rw2Encoding.Packed => "Panasonic packed 12-bit",
      _ => $"Panasonic RawFormat {header.RawFormat}",
    },
  };

  private static Rw2Header _ReadHeader(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (!Claims(data))
      throw new InvalidDataException("Not a Panasonic RW2/RWL/RAW file.");

    var tags = new Directory(data);
    var width = (int)tags.Number(0x02);
    var height = (int)tags.Number(0x03);
    if (width <= 0 || height <= 0)
      throw new InvalidDataException("The Panasonic header states no sensor size.");
    if ((long)width * height > _MaxSamples)
      throw new InvalidDataException($"A sensor of {width}×{height} is larger than any camera's.");

    var bits = Math.Clamp((int)tags.Number(0x0A, 12), 8, 16);
    var rawFormat = (int)tags.Number(0x2D);
    var fileLength = (long)data.Length;

    // RW2 files name their strip in a tag of their own; the old .RAW files use StripOffsets.
    Rw2Encoding encoding;
    long offset;
    var split = PanasonicV4Decompressor.RawOffsetSplit;
    PanasonicV8Parameters? v8 = null;
    if (tags.Has(0x118, 4)) {
      offset = tags.Number(0x118);
      encoding = rawFormat switch {
        <= 4 => Rw2Encoding.V4,
        5 => Rw2Encoding.V5,
        6 => Rw2Encoding.V6,
        7 => Rw2Encoding.V7,
        8 => Rw2Encoding.V8,
        _ => Rw2Encoding.Unknown,
      };
      if (encoding == Rw2Encoding.V8)
        v8 = _V8Parameters(tags);
    } else {
      offset = tags.Number(0x111);
      if (offset <= 0)
        throw new InvalidDataException("The Panasonic header names no strip.");

      split = 0;
      var stored = tags.Number(0x117) is > 0 and var count ? count : Math.Max(0, fileLength - offset);
      var pixels = (long)width * height;
      encoding = (fileLength - offset) / (width * 8 / 7) == height ? Rw2Encoding.V4
        : stored >= pixels * 2 ? Rw2Encoding.Unpacked
        : stored * 5 >= pixels * 8 ? Rw2Encoding.Packed
        : Rw2Encoding.Unknown;
      if (encoding == Rw2Encoding.Unknown)
        throw new InvalidDataException($"The {stored} bytes of the Panasonic strip fit none of its layouts for {width}×{height}.");
    }

    // Whether the strip is really there is the decoder's business: the headers alone stay readable.
    if (encoding != Rw2Encoding.V8 && offset is <= 0 or > int.MaxValue)
      throw new InvalidDataException("The Panasonic strip lies outside the file.");
    if (encoding is Rw2Encoding.V5 or Rw2Encoding.V6 or Rw2Encoding.V7 && bits is not (12 or 14))
      throw new InvalidDataException($"Panasonic RawFormat {rawFormat} stores 12 or 14 bits per sample, not {bits}.");
    if (encoding is Rw2Encoding.Unpacked or Rw2Encoding.Packed)
      bits = 12;

    // Tag 0x09 numbers the four Bayer phases from red top-left.
    var pattern = tags.Number(0x09, 1) switch {
      2 => new byte[] { 1, 0, 2, 1 },
      3 => new byte[] { 1, 2, 0, 1 },
      4 => new byte[] { 2, 1, 1, 0 },
      _ => new byte[] { 0, 1, 1, 2 },
    };

    // RawFormat 4 states its black levels 15 below where they are.
    var add = rawFormat == 4 ? 15 : 0;
    Span<int> black = [(int)tags.Number(0x1C) + add, (int)tags.Number(0x1D) + add, (int)tags.Number(0x1E) + add];
    var blackLevels = new int[4];
    for (var i = 0; i < 4; ++i)
      blackLevels[i] = black[pattern[i]];

    // The linearity limits, the largest of them as the white level; the 12- and 14-bit full-scale
    // values are lowered as LibRaw lowers them, because those sensors clip just below.
    var white = 0;
    for (ushort tag = 0x0E; tag <= 0x10; ++tag) {
      var limit = (int)tags.Number(tag);
      if (limit == 16383)
        limit -= 64;
      if (limit == 4095)
        limit -= 16;
      white = Math.Max(white, limit);
    }
    if (white == 0)
      white = (1 << bits) - 1;

    float[]? balance = null;
    if (tags.Number(0x24) is > 0 and var red && tags.Number(0x25) is > 0 and var green && tags.Number(0x26) is > 0 and var blue)
      balance = [red, green, blue];
    else if (tags.Number(0x11) is > 0 and var redRatio && tags.Number(0x12) is > 0 and var blueRatio)
      balance = [redRatio / 256f, 1f, blueRatio / 256f];

    return new(width, height, bits, rawFormat, encoding, (int)Math.Min(offset, int.MaxValue), split, v8, pattern, blackLevels, white, balance,
      _Crop(tags, 0x30, 0x2F, 0x32, 0x31, width, height) ?? _Crop(tags, 0x05, 0x04, 0x07, 0x06, width, height) ?? (0, 0, width, height));
  }

  /// <summary>A crop from its four edge tags, where all four are there and make sense.</summary>
  private static (int, int, int, int)? _Crop(Directory tags, ushort leftTag, ushort topTag, ushort rightTag, ushort bottomTag, int width, int height) {
    if (!tags.Has(leftTag) || !tags.Has(topTag) || !tags.Has(rightTag) || !tags.Has(bottomTag))
      return null;

    int left = (int)tags.Number(leftTag), top = (int)tags.Number(topTag), right = (int)tags.Number(rightTag), bottom = (int)tags.Number(bottomTag);
    return left < right && top < bottom && right <= width && bottom <= height ? (left, top, right - left, bottom - top) : null;
  }

  private static PanasonicV8Parameters _V8Parameters(Directory tags) {
    var p = new PanasonicV8Parameters {
      Maximum = tags.Number(0x3B, 0, 3),
      StripColumns = (int)tags.Number(0x42, 0, 3),
      StripRows = (int)tags.Number(0x43, 0, 3),
    };
    for (var i = 0; i < 4; ++i)
      p.Initial[i] = tags.Number((ushort)(0x3C + i), 0, 3);

    // Each table is a count followed by its entries, at a fixed length.
    if (tags.Table(0x39, 26) is { } slopes)
      for (var i = 0; i < Math.Min(6, (int)_U16(slopes, 0)); ++i)
        p.GammaSlopes[i] = BinaryPrimitives.ReadUInt32LittleEndian(slopes.AsSpan(2 + i * 4));
    if (tags.Table(0x3A, 26) is { } points)
      for (var i = 0; i < Math.Min(6, (int)_U16(points, 0)); ++i)
        p.GammaPoints[i] = _U16(points, 4 + i * 4);
    if (tags.Table(0x40, 70) is { } codes)
      for (var i = 0; i < Math.Min(17, (int)_U16(codes, 0)); ++i) {
        p.CodeLengths[i] = Math.Min(16u, _U16(codes, 2 + i * 4));
        p.Codes[i] = Math.Min(0xFFFu, _U16(codes, 4 + i * 4));
      }
    if (tags.Table(0x41, 36) is { } shifts)
      for (var i = 0; i < Math.Min(17, (int)_U16(shifts, 0)); ++i)
        p.Shifts[i] = Math.Min(64u, _U16(shifts, 2 + i * 2));
    if (tags.Table(0x44, 50) is { } offsets)
      for (var i = 0; i < Math.Min(12, (int)_U16(offsets, 0)); ++i)
        p.Offsets[i] = BinaryPrimitives.ReadUInt32LittleEndian(offsets.AsSpan(2 + i * 4));
    if (tags.Table(0x45, 50) is { } lefts)
      for (var i = 0; i < Math.Min(12, (int)_U16(lefts, 0)); ++i)
        p.Lefts[i] = (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(lefts.AsSpan(2 + i * 4)));
    if (tags.Table(0x46, 50) is { } lengths)
      for (var i = 0; i < Math.Min(12, (int)_U16(lengths, 0)); ++i)
        p.BitLengths[i] = BinaryPrimitives.ReadUInt32LittleEndian(lengths.AsSpan(2 + i * 4));
    if (tags.Table(0x47, 26) is { } widths)
      for (var i = 0; i < Math.Min(12, (int)_U16(widths, 0)); ++i)
        p.Widths[i] = (int)_U16(widths, 2 + i * 2);
    if (tags.Table(0x48, 26) is { } heights)
      for (var i = 0; i < Math.Min(12, (int)_U16(heights, 0)); ++i)
        p.Heights[i] = (int)_U16(heights, 2 + i * 2);

    return p;
  }

  private static uint _U16(byte[] bytes, int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at));

  /// <summary>The first directory's entries, by tag.</summary>
  private sealed class Directory {
    private readonly byte[] _data;
    private readonly Dictionary<ushort, (ushort Type, uint Count, int ValueAt)> _entries = [];

    public Directory(byte[] data) {
      this._data = data;
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
      if (offset < 8 || offset > data.Length - 2L)
        throw new InvalidDataException("The Panasonic directory lies outside the file.");

      var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)offset));
      if (offset + 2L + count * 12L > data.Length)
        throw new InvalidDataException("The Panasonic directory is truncated.");

      for (var i = 0; i < count; ++i) {
        var at = (int)offset + 2 + i * 12;
        var tag = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
        var type = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 2));
        var n = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 4));
        var size = n * (long)(type switch { 3 or 8 => 2, 4 or 9 or 11 => 4, 5 or 10 or 12 => 8, _ => 1 });
        var valueAt = size <= 4 ? at + 8 : (long)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 8));
        if (valueAt + size > data.Length)
          continue; // a value past the end of the file is as good as absent
        this._entries.TryAdd(tag, (type, n, (int)valueAt));
      }
    }

    public bool Has(ushort tag) => this._entries.ContainsKey(tag);

    public bool Has(ushort tag, ushort type) => this._entries.TryGetValue(tag, out var e) && e.Type == type;

    /// <summary>The tag's first value as a SHORT or LONG, or <paramref name="fallback"/>; with <paramref name="type"/> only of that type.</summary>
    public uint Number(ushort tag, uint fallback = 0, ushort type = 0) {
      if (!this._entries.TryGetValue(tag, out var e) || e.Count == 0 || type != 0 && e.Type != type)
        return fallback;

      return e.Type switch {
        3 or 8 => BinaryPrimitives.ReadUInt16LittleEndian(this._data.AsSpan(e.ValueAt)),
        4 or 9 => BinaryPrimitives.ReadUInt32LittleEndian(this._data.AsSpan(e.ValueAt)),
        _ => fallback,
      };
    }

    /// <summary>An UNDEFINED tag's bytes, where it is exactly <paramref name="length"/> long.</summary>
    public byte[]? Table(ushort tag, int length)
      => this._entries.TryGetValue(tag, out var e) && e.Type == 7 && e.Count == length ? this._data.AsSpan(e.ValueAt, length).ToArray() : null;
  }
}

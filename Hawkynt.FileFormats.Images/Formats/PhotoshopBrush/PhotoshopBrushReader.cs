using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.PhotoshopBrush;

/// <summary>Reads sets of Adobe Photoshop brushes (.abr) from bytes, streams, or file paths.</summary>
/// <remarks>Converted from <c>src/abr.ts</c> of ag-psd; see the notice beside this file.</remarks>
public static class PhotoshopBrushReader {

  internal const int Computed = 1;
  internal const int Sampled = 2;
  internal const int ComputedSize = 14;

  /// <summary>What precedes the bounds of a tip in a brush of version 1; the name comes in between in version 2.</summary>
  internal const int SampledFieldsSize = 6;
  internal const int ShortBoundsSize = 1 + 4 * 2;

  /// <summary>Four numbers for the bounds, the depth and the compression.</summary>
  internal const int TipHeaderSize = 4 * 4 + 2 + 1;

  /// <summary>What lies between the id and the bounds of a tip: bounds and depth in short in the first form.</summary>
  internal const int FirstFormSize = 4 * 2 + 2;

  /// <summary>
  /// In the second form it is Photoshop's virtual memory array list: its head, bounds, the number of channels, 55 that are
  /// not there, and the head of the one that is.
  /// </summary>
  internal const int SecondFormSize = 264;

  private readonly record struct _Tip(int Left, int Top, int Width, int Height, int Depth, bool IsPacked) {
    public int Stride => PhotoshopSampledBrush.StrideOf(this.Width, this.Depth);

    public ImageInfo ToInfo(int count) => new(this.Width, this.Height, this.Depth, "Grayscale", this.IsPacked ? "PackBits" : "None", count);
  }

  public static PhotoshopBrushFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Photoshop brush file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static PhotoshopBrushFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static PhotoshopBrushFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static PhotoshopBrushFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 4)
      throw new InvalidDataException("A Photoshop brush file has at least 4 bytes.");

    var version = BinaryPrimitives.ReadUInt16BigEndian(data);
    var second = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    var result = version switch {
      1 or 2 => new() { Version = version, Brushes = _ReadList(data[4..], version, second) },
      6 or 7 or 9 or 10 when second is 1 or 2 => _ReadSections(data, version, second),
      6 or 7 or 9 or 10 => throw new InvalidDataException($"Photoshop brushes of version {version}.{second} are unknown, there are .1 and .2."),
      _ => throw new InvalidDataException($"Photoshop brushes of version {version} are unknown, there are 1, 2, 6, 7, 9 and 10."),
    };

    if (!result.SampledBrushes.Any())
      throw new NotSupportedException("This Photoshop brush file has no sampled brush, only brushes that Photoshop computes from numbers; there is no picture in it.");

    return result;
  }

  // ------------------------------------------------------------------------------------------
  // Versions 1 and 2
  // ------------------------------------------------------------------------------------------

  private static List<PhotoshopBrushEntry> _ReadList(ReadOnlySpan<byte> data, int version, int count) {
    var result = new List<PhotoshopBrushEntry>();
    for (var i = 0; i < count; ++i)
      try {
        result.Add(_ReadBrush(_NextBrush(ref data, out var kind), kind, version));
      } catch (InvalidDataException exception) {
        throw new InvalidDataException($"Photoshop brush {i + 1} of {count}: {exception.Message}", exception);
      }

    return result;
  }

  private static ReadOnlySpan<byte> _NextBrush(ref ReadOnlySpan<byte> data, out int kind) {
    if (data.Length < 6)
      throw new InvalidDataException("the file ends before it.");

    kind = BinaryPrimitives.ReadUInt16BigEndian(data);
    var size = BinaryPrimitives.ReadUInt32BigEndian(data[2..]);
    if (size > data.Length - 6)
      throw new InvalidDataException($"it has {size} bytes, {data.Length - 6} are left.");

    var result = data.Slice(6, (int)size);
    data = data[(6 + (int)size)..];
    return result;
  }

  private static PhotoshopBrushEntry _ReadBrush(ReadOnlySpan<byte> data, int kind, int version) {
    switch (kind) {
      case Computed when data.Length >= ComputedSize:
        return new PhotoshopComputedBrush {
          Miscellaneous = BinaryPrimitives.ReadUInt32BigEndian(data),
          Spacing = BinaryPrimitives.ReadUInt16BigEndian(data[4..]),
          Diameter = BinaryPrimitives.ReadUInt16BigEndian(data[6..]),
          Roundness = BinaryPrimitives.ReadUInt16BigEndian(data[8..]),
          Angle = BinaryPrimitives.ReadInt16BigEndian(data[10..]),
          Hardness = BinaryPrimitives.ReadUInt16BigEndian(data[12..]),
        };
      case Sampled when data.Length >= SampledFieldsSize:
        var rest = data[SampledFieldsSize..];
        var name = version == 2 ? _ReadName(ref rest) : null;
        if (rest.Length < ShortBoundsSize)
          throw new InvalidDataException("it ends before its bounds.");

        return _ReadTip(rest[ShortBoundsSize..]) with {
          Miscellaneous = BinaryPrimitives.ReadUInt32BigEndian(data),
          Spacing = BinaryPrimitives.ReadUInt16BigEndian(data[4..]),
          Name = name,
          IsAntialiased = rest[0] != 0,
        };
      case Computed or Sampled:
        throw new InvalidDataException($"its {data.Length} bytes are too few.");
      default:
        throw new InvalidDataException($"kind {kind} is unknown, there are computed (1) and sampled ones (2).");
    }
  }

  /// <summary>A count of UTF-16 units, the closing zero among them, and the text.</summary>
  private static string? _ReadName(ref ReadOnlySpan<byte> data) {
    var length = data.Length < 4 ? uint.MaxValue : BinaryPrimitives.ReadUInt32BigEndian(data);
    if (length > (data.Length - 4) / 2)
      throw new InvalidDataException("it ends within its name.");

    var text = data.Slice(4, (int)length * 2);
    data = data[(4 + text.Length)..];
    return length == 0 ? null : Encoding.BigEndianUnicode.GetString(text).TrimEnd('\0');
  }

  // ------------------------------------------------------------------------------------------
  // Versions 6 and up
  // ------------------------------------------------------------------------------------------

  private static PhotoshopBrushFile _ReadSections(ReadOnlySpan<byte> data, int version, int form) {
    var brushes = new List<PhotoshopBrushEntry>();
    var sections = new List<PhotoshopBrushSection>();
    var hasTips = false;

    // Whatever is shorter than the head of a section fills the last one up.
    for (var at = 4; data.Length - at >= 12;) {
      if (!data.Slice(at, 4).SequenceEqual("8BIM"u8))
        throw new InvalidDataException($"Photoshop brushes: no section starts at byte {at}, where the one before it ends.");

      var key = Encoding.Latin1.GetString(data.Slice(at + 4, 4));
      var size = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 8)..]);
      at += 12;
      if (size > data.Length - at)
        throw new InvalidDataException($"Photoshop brushes: the section {key} has {size} bytes, {data.Length - at} are left.");

      var content = data.Slice(at, (int)size);
      if (key == "samp") {
        _ReadTips(content, form, brushes);
        hasTips = true;
      } else
        sections.Add(new(key, content.ToArray()));

      at = _Align(at + (int)size);
    }

    if (!hasTips)
      throw new InvalidDataException("Photoshop brushes: the section samp, which has the tips, is missing.");

    return new() { Version = version, SubVersion = form, Brushes = brushes, Sections = sections };
  }

  private static int _Align(int position) => position + (-position & 3);

  private static void _ReadTips(ReadOnlySpan<byte> data, int form, List<PhotoshopBrushEntry> brushes) {
    while (data.Length >= 4)
      try {
        var entry = _NextTip(ref data);
        var skipped = 1 + entry[0] + (form == 1 ? FirstFormSize : SecondFormSize);
        if (entry.Length < skipped)
          throw new InvalidDataException("it ends before its bounds.");

        brushes.Add(_ReadTip(entry[skipped..]) with { Id = Encoding.Latin1.GetString(entry.Slice(1, entry[0])) });
      } catch (InvalidDataException exception) {
        throw new InvalidDataException($"Photoshop brush tip {brushes.Count + 1}: {exception.Message}", exception);
      }
  }

  private static ReadOnlySpan<byte> _NextTip(ref ReadOnlySpan<byte> data) {
    var size = BinaryPrimitives.ReadUInt32BigEndian(data);
    if (size == 0 || size > data.Length - 4)
      throw new InvalidDataException($"it has {size} bytes, {data.Length - 4} are left.");

    var result = data.Slice(4, (int)size);
    data = data[Math.Min(_Align(4 + (int)size), data.Length)..];
    return result;
  }

  // ------------------------------------------------------------------------------------------
  // Tips, the same in all versions
  // ------------------------------------------------------------------------------------------

  private static _Tip? _ReadTipHeader(ReadOnlySpan<byte> data, out string error) {
    error = "it ends within the head of its tip.";
    if (data.Length < TipHeaderSize)
      return null;

    var top = BinaryPrimitives.ReadInt32BigEndian(data);
    var left = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
    var height = (long)BinaryPrimitives.ReadInt32BigEndian(data[8..]) - top;
    var width = (long)BinaryPrimitives.ReadInt32BigEndian(data[12..]) - left;
    var depth = BinaryPrimitives.ReadUInt16BigEndian(data[16..]);
    var compression = data[18];

    error = $"{width}x{height} pixels; each side has 1 to {PhotoshopSampledBrush.MaximumSize}.";
    if (width is < 1 or > PhotoshopSampledBrush.MaximumSize || height is < 1 or > PhotoshopSampledBrush.MaximumSize)
      return null;

    error = $"{depth} bits a pixel; there are 1, 8 and 16.";
    if (depth is not (1 or 8 or 16))
      return null;

    error = $"compression {compression} is unknown, there are none (0) and PackBits (1).";
    return compression > 1 ? null : new(left, top, (int)width, (int)height, depth, compression == 1);
  }

  private static PhotoshopSampledBrush _ReadTip(ReadOnlySpan<byte> data) {
    if (_ReadTipHeader(data, out var error) is not { } tip)
      throw new InvalidDataException(error);

    data = data[TipHeaderSize..];
    return new() {
      Left = tip.Left,
      Top = tip.Top,
      Width = tip.Width,
      Height = tip.Height,
      BitDepth = tip.Depth,
      PixelData = tip.IsPacked ? _Unpack(data, tip) : _Copy(data, tip),
    };
  }

  private static byte[] _Copy(ReadOnlySpan<byte> data, _Tip tip) {
    var size = tip.Stride * tip.Height;
    if (data.Length < size)
      throw new InvalidDataException($"{tip.Width}x{tip.Height} pixels take {size} bytes, {data.Length} are left.");

    return data[..size].ToArray();
  }

  /// <summary>The packed length of every row in 16 bits, then the rows.</summary>
  private static byte[] _Unpack(ReadOnlySpan<byte> data, _Tip tip) {
    var stride = tip.Stride;

    // Every row has its length, and two bytes make at most one run.
    var least = tip.Height * (2 + (stride + PackBits.MaxRun - 1) / PackBits.MaxRun * 2);
    if (data.Length < least)
      throw new InvalidDataException($"{tip.Width}x{tip.Height} pixels take at least {least} bytes, {data.Length} are left.");

    var result = new byte[stride * tip.Height];
    var rows = data[(tip.Height * 2)..];
    for (var y = 0; y < tip.Height; ++y) {
      var length = BinaryPrimitives.ReadUInt16BigEndian(data[(y * 2)..]);
      if (length > rows.Length)
        throw new InvalidDataException($"row {y} takes {length} bytes, {rows.Length} are left.");

      _UnpackRow(rows[..length], result.AsSpan(y * stride, stride), y);
      rows = rows[length..];
    }

    return result;
  }

  private static void _UnpackRow(ReadOnlySpan<byte> packed, Span<byte> row, int y) {
    while (!row.IsEmpty) {
      if (packed.IsEmpty)
        throw new InvalidDataException($"row {y} ends {row.Length} bytes early.");

      var command = packed[0];
      packed = packed[1..];
      if (command == PackBits.MaxRun)
        continue;

      var isRun = command > PackBits.MaxRun;
      var count = isRun ? 257 - command : command + 1;
      if (count > row.Length || packed.Length < (isRun ? 1 : count))
        throw new InvalidDataException($"row {y} is not packed as its width asks for.");

      if (isRun)
        row[..count].Fill(packed[0]);
      else
        packed[..count].CopyTo(row);

      packed = packed[(isRun ? 1 : count)..];
      row = row[count..];
    }
  }

  // ------------------------------------------------------------------------------------------
  // Without the whole file
  // ------------------------------------------------------------------------------------------

  internal static bool IsBrushSet(ReadOnlySpan<byte> data) {
    if (data.Length < 12)
      return false;

    var version = BinaryPrimitives.ReadUInt16BigEndian(data);
    var second = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    if (version is 6 or 7 or 9 or 10)
      return second is 1 or 2 && data[4..].StartsWith("8BIMsamp"u8);

    if (version is not (1 or 2) || second == 0)
      return false;

    // There are no letters to go by, so the first brush has to make sense.
    var kind = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
    var size = BinaryPrimitives.ReadUInt32BigEndian(data[6..]);
    var brush = data[10..];
    if (kind == Computed)
      return size == ComputedSize && brush.Length >= ComputedSize
        && BinaryPrimitives.ReadUInt16BigEndian(brush[6..]) > 0
        && BinaryPrimitives.ReadUInt16BigEndian(brush[8..]) <= 100
        && BinaryPrimitives.ReadInt16BigEndian(brush[10..]) is >= -360 and <= 360
        && BinaryPrimitives.ReadUInt16BigEndian(brush[12..]) <= 100;

    return kind == Sampled && _FindTip(brush, version) is { } at && _ReadTipHeader(brush[at..], out _) is { } tip
      && size >= at + TipHeaderSize + (tip.IsPacked ? tip.Height * 4 : tip.Height * tip.Stride);
  }

  /// <summary>Where the bounds of a sampled brush start, or null where the data ends before.</summary>
  private static int? _FindTip(ReadOnlySpan<byte> brush, int version) {
    long result = SampledFieldsSize + ShortBoundsSize;
    if (version == 2) {
      if (brush.Length < SampledFieldsSize + 4)
        return null;

      result += 4 + BinaryPrimitives.ReadUInt32BigEndian(brush[SampledFieldsSize..]) * 2L;
    }

    return result <= brush.Length ? (int)result : null;
  }

  internal static ImageInfo? ReadInfo(ReadOnlySpan<byte> data) {
    if (!IsBrushSet(data))
      return null;

    var version = BinaryPrimitives.ReadUInt16BigEndian(data);
    var second = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    return version < 3 ? _ReadListInfo(data[4..], version, second) : _ReadTipsInfo(data[4..], second);
  }

  private static ImageInfo? _ReadListInfo(ReadOnlySpan<byte> data, int version, int count) {
    _Tip? first = null;
    var sampled = 0;
    for (; count > 0; --count) {
      if (data.Length < 6)
        return null;

      if (BinaryPrimitives.ReadUInt16BigEndian(data) == Sampled) {
        ++sampled;
        first ??= _FindTip(data[6..], version) is { } at ? _ReadTipHeader(data[(6 + at)..], out _) : null;
        if (first == null)
          return null;
      }

      // Of the last brush the head is enough.
      var size = BinaryPrimitives.ReadUInt32BigEndian(data[2..]);
      if (size > data.Length - 6 && count > 1)
        return null;

      data = data[(6 + (int)Math.Min(size, data.Length - 6))..];
    }

    return first?.ToInfo(sampled);
  }

  private static ImageInfo? _ReadTipsInfo(ReadOnlySpan<byte> data, int form) {
    if (data.Length < 12)
      return null;

    var left = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    data = data[12..];
    _Tip? first = null;
    var count = 0;
    while (left >= 4) {
      if (data.Length < 5)
        return null;

      var size = BinaryPrimitives.ReadUInt32BigEndian(data);
      var at = 4 + 1 + data[4] + (form == 1 ? FirstFormSize : SecondFormSize);
      first ??= at <= data.Length ? _ReadTipHeader(data[at..], out _) : null;
      if (first == null || size == 0 || size > left - 4)
        return null;

      ++count;
      var step = Math.Min(4 + (long)size + (-size & 3), left);
      left -= (uint)step;
      if (left < 4)
        break;

      if (step > data.Length)
        return null;

      data = data[(int)step..];
    }

    return first?.ToInfo(count);
  }
}

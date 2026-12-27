using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Hips;

/// <summary>Reads HIPS-1 and HIPS-2 image sequences.</summary>
public static class HipsReader {

  /// <summary>How long a header line may be before the bytes are taken for something else.</summary>
  private const int _LONGEST_LINE = 1 << 16;

  public static HipsFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("HIPS file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static HipsFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static HipsFile FromSpan(ReadOnlySpan<byte> data) {
    if (!TryParseHeader(data, out var header, out var offset, out var error))
      throw new InvalidDataException(error);

    var frameBytes = HipsFile.FrameBytes(header.PixelFormat, header.Width, header.Height);
    var total = frameBytes * header.FrameCount;
    if (total > data.Length - offset)
      throw new InvalidDataException($"HIPS file holds {data.Length - offset} bytes of samples where {header.FrameCount} frame(s) of {header.Width}x{header.Height} {header.PixelFormat} need {total}.");

    var samples = data.Slice(offset, (int)total);
    return new() {
      IsHips2 = header.IsHips2,
      OriginalName = header.OriginalName,
      SequenceName = header.SequenceName,
      OriginalDate = header.OriginalDate,
      FrameCount = header.FrameCount,
      Width = header.Width,
      Height = header.Height,
      Region = header.Region,
      BitsPerPixel = header.BitsPerPixel,
      PixelFormat = header.PixelFormat,
      ColorCount = header.ColorCount,
      History = header.History,
      Description = header.Description,
      Parameters = header.Parameters,
      IsBigEndian = _LooksBigEndian(header.PixelFormat, samples),
      Data = samples.ToArray(),
      TrailingData = data[(offset + (int)total)..].ToArray(),
    };
  }

  /// <summary>Whether floating-point samples make sense only when read big-endian (a hypothesis; HIPS records no byte order).</summary>
  private static bool _LooksBigEndian(HipsPixelFormat format, ReadOnlySpan<byte> samples) {
    var size = format switch {
      HipsPixelFormat.Float or HipsPixelFormat.Complex => 4,
      HipsPixelFormat.Double or HipsPixelFormat.DoubleComplex => 8,
      _ => 0,
    };
    if (size == 0)
      return false;

    var little = 0;
    var big = 0;
    for (var at = 0; at + size <= samples.Length && at < size * 4096; at += size) {
      var (l, b) = size == 4
        ? ((double)BitConverter.ToSingle(_Ordered(samples.Slice(at, 4), false)), (double)BitConverter.ToSingle(_Ordered(samples.Slice(at, 4), true)))
        : (BitConverter.ToDouble(_Ordered(samples.Slice(at, 8), false)), BitConverter.ToDouble(_Ordered(samples.Slice(at, 8), true)));
      little += _Plausible(l) ? 1 : 0;
      big += _Plausible(b) ? 1 : 0;
    }

    return big > little;
  }

  private static byte[] _Ordered(ReadOnlySpan<byte> bytes, bool bigEndian) {
    var copy = bytes.ToArray();
    if (bigEndian == BitConverter.IsLittleEndian)
      Array.Reverse(copy);

    return copy;
  }

  private static bool _Plausible(double value) => value == 0 || (double.IsFinite(value) && Math.Abs(value) is > 1e-30 and < 1e30);

  /// <summary>Reads bytes as <c>fgets</c> and <c>fscanf</c> do.</summary>
  private ref struct _Cursor(ReadOnlySpan<byte> data) {

    private readonly ReadOnlySpan<byte> _data = data;

    public int Position;

    public readonly bool AtEnd => this.Position >= this._data.Length;

    /// <summary>One line without its LF; null where the bytes end before one.</summary>
    public string? Line() {
      var rest = this._data[this.Position..];
      var end = rest[..Math.Min(rest.Length, _LONGEST_LINE)].IndexOf((byte)'\n');
      if (end < 0)
        return null;

      this.Position += end + 1;
      return Encoding.Latin1.GetString(rest[..end]);
    }

    /// <summary>A whole number after blanks and line ends, as <c>%d</c> reads it; null where there is none.</summary>
    public long? Number() {
      this._SkipSpace();
      var start = this.Position;
      if (!this.AtEnd && this._data[this.Position] is (byte)'-' or (byte)'+')
        ++this.Position;

      var digits = this.Position;
      while (!this.AtEnd && char.IsAsciiDigit((char)this._data[this.Position]) && this.Position - digits < 12)
        ++this.Position;

      if (this.Position == digits)
        return null;

      return long.Parse(this._data[start..this.Position], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    /// <summary>A word after blanks, as <c>%s</c> reads it.</summary>
    public string? Word() {
      this._SkipSpace();
      var start = this.Position;
      while (!this.AtEnd && !char.IsWhiteSpace((char)this._data[this.Position]) && this.Position - start < _LONGEST_LINE)
        ++this.Position;

      return this.Position == start ? null : Encoding.Latin1.GetString(this._data[start..this.Position]);
    }

    /// <summary>The rest of the line, LF included; false where the bytes end first.</summary>
    public bool SkipLine() {
      var end = this._data[this.Position..].IndexOf((byte)'\n');
      if (end < 0)
        return false;

      this.Position += end + 1;
      return true;
    }

    public ReadOnlySpan<byte> Take(int count) {
      if (count < 0 || count > this._data.Length - this.Position)
        return default;

      var taken = this._data.Slice(this.Position, count);
      this.Position += count;
      return taken;
    }

    private void _SkipSpace() {
      while (!this.AtEnd && char.IsWhiteSpace((char)this._data[this.Position]))
        ++this.Position;
    }
  }

  /// <summary>Parses the header; <paramref name="offset"/> is where the samples start.</summary>
  internal static bool TryParseHeader(ReadOnlySpan<byte> data, out HipsFile header, out int offset, out string error) {
    header = null!;
    offset = 0;
    var cursor = new _Cursor(data);
    var first = cursor.Line();
    if (first == null) {
      error = "Not a HIPS file: no header line.";
      return false;
    }

    var isHips2 = first == "HIPS";
    string? originalName = isHips2 ? cursor.Line() : first;
    var sequenceName = cursor.Line();
    var frames = cursor.Number();
    if (originalName == null || sequenceName == null || frames == null || !cursor.SkipLine()) {
      error = "HIPS header ends before its frame count.";
      return false;
    }

    var date = cursor.Line();
    if (date == null) {
      error = "HIPS header ends before its date.";
      return false;
    }

    var numbers = new long[isHips2 ? 8 : 5];
    for (var i = 0; i < numbers.Length; ++i)
      if (cursor.Number() is { } n)
        numbers[i] = n;
      else {
        error = "HIPS header ends or breaks inside its sizes.";
        return false;
      }

    long width, height, code, colors = 1, bits = 8;
    (int, int, int, int) region;
    var history = "";
    var description = "";
    var parameters = new List<HipsParameter>();
    if (isHips2) {
      (height, width) = (numbers[0], numbers[1]);
      region = ((int)Math.Clamp(numbers[2], int.MinValue, int.MaxValue), (int)Math.Clamp(numbers[3], int.MinValue, int.MaxValue),
        (int)Math.Clamp(numbers[4], int.MinValue, int.MaxValue), (int)Math.Clamp(numbers[5], int.MinValue, int.MaxValue));
      (code, colors) = (numbers[6], numbers[7]);
      if (!_Text(ref cursor, out history) || !_Text(ref cursor, out description)) {
        error = "HIPS-2 history or description is cut off or has no size.";
        return false;
      }

      if (!_Parameters(ref cursor, parameters, out error))
        return false;
    } else {
      (height, width, bits) = (numbers[0], numbers[1], numbers[2]);
      var packing = numbers[3];
      code = numbers[4];
      region = ((int)Math.Clamp(height, 0, int.MaxValue), (int)Math.Clamp(width, 0, int.MaxValue), 0, 0);
      if (code == 0 && packing is 1 or 2)
        code = packing == 1 ? 30 : 31;

      if (!cursor.SkipLine()) {
        error = "HIPS-1 header ends after its sizes.";
        return false;
      }

      // The history is one line, carried on to the next while a line ends in "|\".
      var builder = new StringBuilder();
      while (true) {
        var line = cursor.Line();
        if (line == null) {
          error = "HIPS-1 header ends inside its history.";
          return false;
        }

        builder.Append(line).Append('\n');
        if (line.Length < 2 || line[^2] != '|')
          break;
      }

      history = builder.ToString();
      builder.Clear();
      while (true) {
        var line = cursor.Line();
        if (line == null) {
          error = "HIPS-1 header never ends: no line \".\" after its description.";
          return false;
        }

        if (line == ".")
          break;

        builder.Append(line).Append('\n');
      }

      description = builder.ToString();
    }

    if (!Enum.IsDefined(typeof(HipsPixelFormat), (int)Math.Clamp(code, int.MinValue, int.MaxValue))) {
      error = code switch {
        5 => "HIPS pixel format 5 (ASCII) is not read.",
        10 or 11 => $"HIPS pixel format {code} (quad tree) is not read.",
        12 => "HIPS pixel format 12 (histogram) is not read.",
        13 => "HIPS pixel format 13 (spanning tree) is not read.",
        24 => "HIPS pixel format 24 (3-D plot) is not read.",
        40 => "HIPS pixel format 40 (mixed frames) is not read.",
        50 or 51 => $"HIPS pixel format {code} (pyramid) is not read.",
        _ => $"HIPS pixel format {code} is not one this reader knows.",
      };
      return false;
    }

    if (width < 1 || height < 1 || frames < 1 || colors < 1) {
      error = $"HIPS sequence of {frames} frame(s) of {width}x{height} with {colors} colour(s) has nothing in it.";
      return false;
    }

    var format = (HipsPixelFormat)code;
    if (width > int.MaxValue || height > int.MaxValue || frames > int.MaxValue
        || HipsFile.FrameBytes(format, (int)width, (int)height) * frames > int.MaxValue) {
      error = $"HIPS sequence states {frames} frame(s) of {width}x{height}, more than can be held.";
      return false;
    }

    header = new() {
      IsHips2 = isHips2, OriginalName = originalName, SequenceName = sequenceName, OriginalDate = date,
      FrameCount = (int)frames.Value, Width = (int)width, Height = (int)height, Region = region,
      BitsPerPixel = (int)Math.Clamp(bits, int.MinValue, int.MaxValue), PixelFormat = format, ColorCount = (int)Math.Min(colors, int.MaxValue),
      History = history, Description = description, Parameters = parameters,
    };
    offset = cursor.Position;
    error = "";
    return true;
  }

  /// <summary>A size on a line of its own, then that many bytes of text.</summary>
  private static bool _Text(ref _Cursor cursor, out string text) {
    text = "";
    if (cursor.Number() is not { } size || size < 0 || size > int.MaxValue || !cursor.SkipLine())
      return false;

    var bytes = cursor.Take((int)size);
    if (bytes.Length != size)
      return false;

    text = Encoding.Latin1.GetString(bytes);
    return true;
  }

  private static bool _Parameters(ref _Cursor cursor, List<HipsParameter> parameters, out string error) {
    if (cursor.Number() is not { } count || count < 0 || count > 1 << 16 || !cursor.SkipLine()) {
      error = "HIPS-2 parameter count is missing or out of range.";
      return false;
    }

    var arrays = new List<(string Name, char Type, int Count, long Offset)>();
    var order = new List<(string Name, char Type, int Count, string Value, int Array)>();
    for (var i = 0; i < count; ++i) {
      var name = cursor.Word();
      var type = cursor.Word();
      var values = cursor.Number();
      if (name == null || type is not ("c" or "b" or "s" or "i" or "f") || values is not { } n || n < 1 || n > int.MaxValue) {
        error = $"HIPS-2 parameter {i + 1} is not \"name type count value\".";
        return false;
      }

      if (n == 1) {
        var value = cursor.Word();
        if (value == null || !cursor.SkipLine()) {
          error = $"HIPS-2 parameter {name} has no value.";
          return false;
        }

        order.Add((name, type[0], 1, value, -1));
      } else {
        if (cursor.Number() is not { } at || !cursor.SkipLine()) {
          error = $"HIPS-2 parameter {name} has no offset.";
          return false;
        }

        order.Add((name, type[0], (int)n, "", arrays.Count));
        arrays.Add((name, type[0], (int)n, at));
      }
    }

    if (cursor.Number() is not { } binary || binary < 0 || binary > int.MaxValue || !cursor.SkipLine()) {
      error = "HIPS-2 binary parameter size is missing.";
      return false;
    }

    var datas = new List<byte[]>();
    long position = 0;
    foreach (var (name, type, values, at) in arrays) {
      if (at != position) {
        error = $"HIPS-2 parameter {name} says it lies at {at} of the binary area, where {position} is next.";
        return false;
      }

      var size = ((long)values * HipsParameter.SizeOf(type) + 3) & ~3L;
      if (size > int.MaxValue) {
        error = $"HIPS-2 parameter {name} is too large.";
        return false;
      }

      var bytes = cursor.Take((int)size);
      if (bytes.Length != size) {
        error = $"HIPS-2 parameter {name} is cut off.";
        return false;
      }

      datas.Add(bytes[..(values * HipsParameter.SizeOf(type))].ToArray());
      position += size;
    }

    if (position != binary) {
      error = $"HIPS-2 binary area is {binary} bytes but its parameters take {position}.";
      return false;
    }

    foreach (var (name, type, values, value, array) in order)
      parameters.Add(new(name, type, values, value, array < 0 ? [] : datas[array]));

    error = "";
    return true;
  }
}

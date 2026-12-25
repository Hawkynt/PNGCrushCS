using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.CameraRaw;

/// <summary>Kodak sensor data: the 65000 compression (CFA, RGB and YCbCr), the DC40/DC50 RADC coding, the DC120's
/// rotated rows and its JPEG variant, EasyShare and P-series packed twelve-bit data, and eight-bit DCS data expanded
/// through the GrayResponseCurve.</summary>
/// <remarks>Ported from LibRaw (LGPL-2.1): <c>kodak_decoders.cpp</c>, <c>generic.cpp</c>, the Kodak branches of
/// <c>identify.cpp</c> and <c>tiff.cpp</c>, and <c>parse_kodak_ifd</c>; see Kodak/SPEC.md. Samples are what LibRaw keeps
/// in <c>raw_image</c>: the whole stored raster after the camera's expansion curve, nothing subtracted or scaled.</remarks>
internal static class KodakSensorDecoder {

  internal enum Layout { Cfa65000, Rgb65000, YCbCr65000, Radc, Dc120, Dc120Jpeg, Packed12, EightBit, LosslessJpeg }

  private const int _ClaimWindow = 1 << 20;
  private const long _MaxSamples = 1L << 28;

  /// <summary>What the headers say: layout, geometry, where the data is, and the curve.</summary>
  internal sealed record Plan(Layout Layout, int Width, int Height, long Offset, long Length, bool LittleEndian,
    ushort[]? Curve, byte[] Cfa, int AbsoluteBits, int CropLeft, int CropWidth, string Model);

  internal static bool Claims(ReadOnlySpan<byte> data) {
    if (data.Length < 8 || !_HasTiffMagic(data))
      return false;
    try {
      var bytes = data.Length > _ClaimWindow ? data[.._ClaimWindow].ToArray() : data.ToArray();
      return _TryPlan(bytes, checkGeometry: false, requirePayload: false) is not null;
    } catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException) {
      return false;
    }
  }

  internal static CameraRawSensor ReadHeader(byte[] data) => _Sensor(_Plan(data, requirePayload: false), []);

  internal static CameraRawSensor Decode(byte[] data) {
    var plan = _Plan(data);
    var payload = data.AsSpan((int)plan.Offset, (int)Math.Min(plan.Length, data.Length - plan.Offset));
    var samples = plan.Layout switch {
      Layout.Cfa65000 => _Cfa65000(payload, plan),
      Layout.Rgb65000 => _Rgb65000(payload, plan),
      Layout.YCbCr65000 => _YCbCr65000(payload, plan),
      Layout.Radc => KodakRadcDecoder.Decode(payload, plan.Width, plan.Height, plan.AbsoluteBits),
      Layout.Dc120 => _Dc120(payload, plan),
      Layout.Dc120Jpeg => _Dc120Jpeg(payload, plan),
      Layout.Packed12 => _Packed12(payload, plan),
      Layout.LosslessJpeg => _LosslessJpeg(payload, plan),
      _ => _EightBit(payload, plan),
    };
    return _Sensor(plan, samples);
  }

  private static CameraRawSensor _Sensor(Plan plan, ushort[] samples) {
    var channels = plan.Layout is Layout.Rgb65000 or Layout.YCbCr65000 ? 3 : 1;
    var white = plan.Layout switch {
      Layout.Radc => 0x3FFF,
      Layout.Dc120 => 0xFF,
      Layout.Dc120Jpeg => 0x1FE,
      Layout.Packed12 or Layout.Rgb65000 => 0xFFF,
      Layout.EightBit => plan.Curve is { } c ? c[0xFF] : 0xFF,
      _ => plan.Curve is { } curve ? curve[0xFFF] : 0xFFF,
    };
    return new() {
      Width = plan.Width,
      Height = plan.Height,
      Channels = channels,
      Samples = samples,
      BitsPerSample = 16,
      CfaWidth = channels == 1 ? 2 : 0,
      CfaHeight = channels == 1 ? 2 : 0,
      CfaPattern = channels == 1 ? plan.Cfa : [],
      WhiteLevel = Math.Max(1, (int)white),
      CropLeft = plan.CropLeft,
      CropWidth = plan.CropWidth,
      Codec = plan.Layout switch {
        Layout.Cfa65000 => "Kodak 65000",
        Layout.Rgb65000 => "Kodak 65000 RGB",
        Layout.YCbCr65000 => "Kodak 65000 YCbCr",
        Layout.Radc => "Kodak RADC",
        Layout.Dc120 => "Kodak DC120",
        Layout.Dc120Jpeg => "Kodak DC120 JPEG",
        Layout.Packed12 => "Kodak packed 12-bit",
        Layout.LosslessJpeg => "Kodak lossless JPEG",
        _ => "Kodak 8-bit",
      },
    };
  }

  internal static string Model(byte[] data) => _Plan(data).Model;

  private static Plan _Plan(byte[] data, bool requirePayload = true)
    => _TryPlan(data, checkGeometry: true, requirePayload) ?? throw new NotSupportedException("Not a Kodak raw whose sensor layout is decoded here.");

  // ------------------------------------------------------------------------------------------------
  // Headers
  // ------------------------------------------------------------------------------------------------

  private static bool _HasTiffMagic(ReadOnlySpan<byte> data)
    => (data[0] == 'I' && data[1] == 'I' && data[2] == 42 && data[3] == 0) || (data[0] == 'M' && data[1] == 'M' && data[2] == 0 && data[3] == 42);

  private readonly record struct Entry(int Type, long Count, long Value);

  private sealed class Tiff(byte[] data) {
    public readonly byte[] Data = data;
    public readonly bool Little = data[0] == 'I';
    public readonly List<Dictionary<int, Entry>> Directories = [];
    public readonly List<Dictionary<int, Entry>> KodakDirectories = [];

    public int U16(long at) => at < 0 || at + 2 > this.Data.Length ? throw new InvalidDataException("TIFF field lies outside the file.")
      : this.Little ? BinaryPrimitives.ReadUInt16LittleEndian(this.Data.AsSpan((int)at)) : BinaryPrimitives.ReadUInt16BigEndian(this.Data.AsSpan((int)at));

    public long U32(long at) => at < 0 || at + 4 > this.Data.Length ? throw new InvalidDataException("TIFF field lies outside the file.")
      : this.Little ? BinaryPrimitives.ReadUInt32LittleEndian(this.Data.AsSpan((int)at)) : BinaryPrimitives.ReadUInt32BigEndian(this.Data.AsSpan((int)at));

    private static int _Size(int type) => type switch { 3 or 8 => 2, 4 or 9 or 11 or 13 => 4, 5 or 10 or 12 => 8, _ => 1 };

    public Dictionary<int, Entry> Read(long offset, HashSet<long> seen) {
      if (!seen.Add(offset) || seen.Count > 64)
        throw new InvalidDataException("TIFF directories loop or are too many.");
      var count = this.U16(offset);
      var entries = new Dictionary<int, Entry>(count);
      for (var i = 0; i < count; ++i) {
        var at = offset + 2 + 12L * i;
        var type = this.U16(at + 2);
        var n = this.U32(at + 4);
        var size = _Size(type) * n;
        entries[this.U16(at)] = new(type, n, size <= 4 ? at + 8 : this.U32(at + 8));
      }

      return entries;
    }

    public long Next(long offset) => this.U32(offset + 2 + 12L * this.U16(offset));

    /// <summary>One integer of a field, any integer type.</summary>
    public long Int(Entry entry, int index = 0) => index >= entry.Count ? throw new InvalidDataException("TIFF field has too few values.")
      : entry.Type == 3 || entry.Type == 8 ? this.U16(entry.Value + 2L * index)
      : entry.Type == 1 || entry.Type == 7 || entry.Type == 6 ? this.Data[(int)Math.Min(entry.Value + index, this.Data.Length - 1)]
      : this.U32(entry.Value + 4L * index);

    public string Text(Entry entry) {
      var start = (int)entry.Value;
      var length = (int)Math.Min(entry.Count, this.Data.Length - start);
      if (start < 0 || length <= 0)
        return string.Empty;
      var end = Array.IndexOf(this.Data, (byte)0, start, length);
      return System.Text.Encoding.ASCII.GetString(this.Data, start, (end < 0 ? start + length : end) - start).Trim();
    }

    public void Walk() {
      var seen = new HashSet<long>();
      var pending = new Queue<long>();
      pending.Enqueue(this.U32(4));
      while (pending.Count > 0) {
        var offset = pending.Dequeue();
        if (offset <= 0 || offset >= this.Data.Length || seen.Contains(offset))
          continue;
        var directory = this.Read(offset, seen);
        this.Directories.Add(directory);
        if (directory.TryGetValue(330, out var subs))
          for (var i = 0; i < Math.Min(subs.Count, 16); ++i)
            pending.Enqueue(this.Int(subs, i));
        foreach (var tag in (ReadOnlySpan<int>)[0x8290, 0xFE00])
          if (directory.TryGetValue(tag, out var kodak) && this.Int(kodak) is var at and > 0 && at < this.Data.Length && !seen.Contains(at))
            this.KodakDirectories.Add(this.Read(at, seen));
        if (this.Directories.Count == 1 || offset == this.U32(4))
          pending.Enqueue(this.Next(offset));
      }
    }

    public Entry? Find(int tag) {
      foreach (var directory in this.Directories)
        if (directory.TryGetValue(tag, out var entry))
          return entry;
      return null;
    }

    public Entry? FindKodak(int tag) {
      foreach (var directory in this.KodakDirectories)
        if (directory.TryGetValue(tag, out var entry))
          return entry;
      return null;
    }
  }

  private static Plan? _TryPlan(byte[] data, bool checkGeometry, bool requirePayload) {
    if (!_HasTiffMagic(data))
      return null;
    var tiff = new Tiff(data);
    tiff.Walk();
    if (tiff.Directories.Count == 0)
      return null;

    var root = tiff.Directories[0];
    var make = root.TryGetValue(271, out var m) ? tiff.Text(m) : string.Empty;
    if (!make.Contains("KODAK", StringComparison.OrdinalIgnoreCase))
      return null;
    var model = root.TryGetValue(272, out var md) ? tiff.Text(md) : string.Empty;

    Plan? plan = null;
    if (model.Contains("DC40", StringComparison.Ordinal) || model.Contains("DC50", StringComparison.Ordinal)) {
      var dc40 = model.Contains("DC40", StringComparison.Ordinal);
      var cbpp = tiff.Find(0x9102) is { } c ? tiff.Int(c) : 0;
      plan = new(Layout.Radc, 768, 512, dc40 ? 1152 : 19712, data.Length - (dc40 ? 1152 : 19712), tiff.Little, null,
        _CfaOf(tiff) ?? [1, 0, 2, 1], cbpp == 243 ? 6 : 5, 0, 0, model);
    } else if (model.Contains("DC120", StringComparison.Ordinal)) {
      var raw = _Largest(tiff, d => _Int(tiff, d, 262) == 32803) ?? throw new InvalidDataException("Kodak DC120 file has no sensor directory.");
      var (offset, length) = _Strip(tiff, raw);
      var jpeg = _Int(tiff, raw, 259) == 7;
      plan = new(jpeg ? Layout.Dc120Jpeg : Layout.Dc120, 848, 976, offset, length, tiff.Little, null, _CfaOf(tiff) ?? [1, 0, 2, 1], 0, 0, 0, model);
    } else if (_Largest(tiff, d => _Int(tiff, d, 259) == 65000 && _Int(tiff, d, 262) == 32803) is { } cfa) {
      plan = _Plan65000(tiff, cfa, Layout.Cfa65000, model);
    } else if (_Largest(tiff, d => _Int(tiff, d, 259) == 65000 && _Int(tiff, d, 262) is 2 or 6) is { } colour) {
      plan = _Plan65000(tiff, colour, _Int(tiff, colour, 262) == 2 ? Layout.Rgb65000 : Layout.YCbCr65000, model);
    } else if (_Largest(tiff, d => _Int(tiff, d, 259) == 7 && _Int(tiff, d, 262) == 32803) is { } lossless) {
      var (offset, length) = _Strip(tiff, lossless);
      var curve = tiff.FindKodak(0x090D) is { } table ? _Curve(tiff, table) : lossless.TryGetValue(291, out var g) ? _Curve(tiff, g) : null;
      plan = new(Layout.LosslessJpeg, (int)_Int(tiff, lossless, 256), (int)_Int(tiff, lossless, 257), offset, length, tiff.Little, curve,
        _CfaOf(tiff) ?? [1, 0, 2, 1], 0, 0, 0, model);
    } else if (tiff.FindKodak(0xFA13) is { } fa13 && tiff.FindKodak(0xFA14) is { } fa14 && tiff.Find(0xFD04) is { } fd04 && fd04.Count >= 13) {
      var offset = tiff.Int(fd04, 4) + tiff.Int(fd04, 12);
      var name = model.StartsWith("KODAK ", StringComparison.OrdinalIgnoreCase) ? model[6..] : model;
      if (name.StartsWith("EasyShare", StringComparison.OrdinalIgnoreCase))
        offset = offset < 0x15000 ? 0x15000 : 0x17000;
      var width = (int)tiff.Int(fa13);
      var height = (int)((tiff.Int(fa14) + 1) & ~1L);
      plan = new(Layout.Packed12, width, height, offset, (long)width * height * 3 / 2, tiff.Little, null, _Fd09(tiff) ?? [2, 1, 1, 0], 0, 0, 0, model);
    } else if (_IsDcsTiffModel(model) && _Largest(tiff, d => _Int(tiff, d, 258) == 8 && _Int(tiff, d, 277, 1) == 1 && _Int(tiff, d, 259, 1) == 1 && d.ContainsKey(273)) is { } eight) {
      var (offset, length) = _Strip(tiff, eight);
      var curve = tiff.Find(291) is { } g ? _Curve(tiff, g) : null;
      var width = (int)_Int(tiff, eight, 256);
      var margins = model.StartsWith("NC2000", StringComparison.Ordinal) || model.StartsWith("EOSDCS", StringComparison.Ordinal) || model.StartsWith("DCS4", StringComparison.Ordinal);
      plan = new(Layout.EightBit, width, (int)_Int(tiff, eight, 257), offset, length, tiff.Little, curve,
        _CfaOf(tiff) ?? [1, 0, 2, 1], 0, margins ? 2 : 0, margins ? width - 4 : 0, model);
    }

    if (plan is null)
      return null;
    if (!checkGeometry)
      return plan;
    if (plan.Width is < 1 or > 65535 || plan.Height is < 1 or > 65535 || (long)plan.Width * plan.Height > _MaxSamples)
      throw new InvalidDataException($"Kodak sensor geometry {plan.Width}×{plan.Height} is not plausible.");
    if (requirePayload && (plan.Offset < 8 || plan.Offset >= data.Length))
      throw new InvalidDataException("Kodak sensor data lies outside the file.");
    return plan;
  }

  /// <summary>The DCS bodies that store their mosaic as a plain eight-bit TIFF strip (LibRaw's eight_bit_load_raw).</summary>
  private static bool _IsDcsTiffModel(string model)
    => model.StartsWith("DCS", StringComparison.Ordinal) || model.StartsWith("EOSDCS", StringComparison.Ordinal)
      || model.StartsWith("NC2000", StringComparison.Ordinal) || model.StartsWith("EOS D2000", StringComparison.Ordinal)
      || model.StartsWith("EOS D6000", StringComparison.Ordinal);

  private static Plan _Plan65000(Tiff tiff, Dictionary<int, Entry> raw, Layout layout, string model) {
    var (offset, length) = _Strip(tiff, raw);
    var curve = tiff.FindKodak(0x090D) is { } table ? _Curve(tiff, table) : null;
    return new(layout, (int)_Int(tiff, raw, 256), (int)_Int(tiff, raw, 257), offset, length, tiff.Little, curve,
      _CfaOf(tiff) ?? [1, 0, 2, 1], 0, 0, 0, model);
  }

  private static long _Int(Tiff tiff, Dictionary<int, Entry> directory, int tag, long fallback = -1)
    => directory.TryGetValue(tag, out var entry) ? tiff.Int(entry) : fallback;

  private static Dictionary<int, Entry>? _Largest(Tiff tiff, Func<Dictionary<int, Entry>, bool> accept) {
    Dictionary<int, Entry>? best = null;
    long bestArea = -1;
    foreach (var directory in tiff.Directories) {
      if (!accept(directory) || !directory.ContainsKey(256) || !directory.ContainsKey(257))
        continue;
      var area = _Int(tiff, directory, 256) * _Int(tiff, directory, 257);
      if (area > bestArea) {
        best = directory;
        bestArea = area;
      }
    }

    return best;
  }

  private static (long Offset, long Length) _Strip(Tiff tiff, Dictionary<int, Entry> directory) {
    if (!directory.TryGetValue(273, out var offsets))
      throw new InvalidDataException("Kodak sensor directory has no data offset.");
    var length = directory.TryGetValue(279, out var counts) ? tiff.Int(counts) : tiff.Data.Length - tiff.Int(offsets);
    return (tiff.Int(offsets), length);
  }

  /// <summary>An expansion table: its values, the last repeated to 65536 entries, as LibRaw's linear_table does.</summary>
  private static ushort[] _Curve(Tiff tiff, Entry table) {
    var length = (int)Math.Min(table.Count, 0x10000);
    if (length < 1)
      throw new InvalidDataException("Kodak expansion table is empty.");
    var curve = new ushort[0x10000];
    for (var i = 0; i < length; ++i)
      curve[i] = (ushort)tiff.U16(table.Value + 2L * i);
    for (var i = length; i < curve.Length; ++i)
      curve[i] = curve[i - 1];
    return curve;
  }

  /// <summary>A 2×2 CFAPattern tag (0 red, 1 green, 2 blue).</summary>
  private static byte[]? _CfaOf(Tiff tiff) {
    foreach (var directory in tiff.Directories)
      if (directory.TryGetValue(33422, out var pattern) && pattern.Count == 4 && _Int(tiff, directory, 33421) is 2 or -1)
        return [(byte)tiff.Int(pattern, 0), (byte)tiff.Int(pattern, 1), (byte)tiff.Int(pattern, 2), (byte)tiff.Int(pattern, 3)];
    return null;
  }

  /// <summary>The P-series and EasyShare CFA tag 0xFD09: four colour indices.</summary>
  private static byte[]? _Fd09(Tiff tiff)
    => tiff.Find(0xFD09) is { Count: 4 } e ? [(byte)tiff.Int(e, 0), (byte)tiff.Int(e, 1), (byte)tiff.Int(e, 2), (byte)tiff.Int(e, 3)] : null;

  // ------------------------------------------------------------------------------------------------
  // 65000
  // ------------------------------------------------------------------------------------------------

  private ref struct Cursor(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    public int Position;
    public byte Next() => this.Position < this._data.Length ? this._data[this.Position++] : throw new InvalidDataException("Kodak sensor data ends early.");
    public int Short(bool little) {
      var a = this.Next();
      var b = this.Next();
      return little ? a | (b << 8) : (a << 8) | b;
    }
  }

  /// <summary>LibRaw's kodak_65000_decode: one segment of differences, or six-word absolute groups when a length
  /// nibble exceeds 12. Returns whether the values are absolute.</summary>
  private static bool _Decode65000(ref Cursor input, short[] output, int count, bool little) {
    var size = (count + 3) & ~3;
    Span<byte> lengths = stackalloc byte[size];
    var save = input.Position;
    for (var i = 0; i < size; i += 2) {
      var c = input.Next();
      lengths[i] = (byte)(c & 15);
      lengths[i + 1] = (byte)(c >> 4);
      if (lengths[i] > 12 || lengths[i + 1] > 12) {
        input.Position = save;
        Span<int> raw = stackalloc int[6];
        for (var k = 0; k < size; k += 8) {
          for (var j = 0; j < 6; ++j)
            raw[j] = input.Short(little);
          output[k] = (short)(raw[0] >> 12 << 8 | raw[2] >> 12 << 4 | raw[4] >> 12);
          output[k + 1] = (short)(raw[1] >> 12 << 8 | raw[3] >> 12 << 4 | raw[5] >> 12);
          for (var j = 0; j < 6; ++j)
            output[k + 2 + j] = (short)(raw[j] & 0xFFF);
        }

        return true;
      }
    }

    long buffer = 0;
    var bits = 0;
    if ((size & 7) == 4) {
      buffer = input.Next() << 8;
      buffer += input.Next();
      bits = 16;
    }

    for (var i = 0; i < size; ++i) {
      int length = lengths[i];
      if (bits < length) {
        for (var j = 0; j < 32; j += 8)
          buffer += (long)input.Next() << (bits + (j ^ 8));
        bits += 32;
      }

      var diff = (int)(buffer & (0xFFFF >> (16 - length)));
      buffer >>= length;
      bits -= length;
      if (length > 0 && (diff & (1 << (length - 1))) == 0)
        diff -= (1 << length) - 1;
      output[i] = (short)diff;
    }

    return false;
  }

  private static ushort _Lookup(ushort[]? curve, int index, int limitBits) {
    if (index is < 0 or >= 0xFFFF)
      throw new InvalidDataException($"Kodak sample index {index} is outside the expansion table.");
    var value = curve?[index] ?? (ushort)index;
    if (value >> limitBits != 0)
      throw new InvalidDataException($"Kodak sample {value} exceeds {limitBits} bits.");
    return value;
  }

  private static ushort[] _Cfa65000(ReadOnlySpan<byte> payload, Plan plan) {
    var samples = new ushort[plan.Width * plan.Height];
    var input = new Cursor(payload);
    var buffer = new short[272];
    Span<int> prediction = stackalloc int[2];
    for (var row = 0; row < plan.Height; ++row)
    for (var col = 0; col < plan.Width; col += 256) {
      prediction.Clear();
      var length = Math.Min(256, plan.Width - col);
      var absolute = _Decode65000(ref input, buffer, length, plan.LittleEndian);
      for (var i = 0; i < length; ++i) {
        var index = absolute ? buffer[i] : (prediction[i & 1] += buffer[i]);
        samples[row * plan.Width + col + i] = _Lookup(plan.Curve, index, 12);
      }
    }

    return samples;
  }

  private static ushort[] _Rgb65000(ReadOnlySpan<byte> payload, Plan plan) {
    var samples = new ushort[plan.Width * plan.Height * 3];
    var input = new Cursor(payload);
    var buffer = new short[776];
    Span<int> rgb = stackalloc int[3];
    var at = 0;
    for (var row = 0; row < plan.Height; ++row)
    for (var col = 0; col < plan.Width; col += 256) {
      var length = Math.Min(256, plan.Width - col);
      var absolute = _Decode65000(ref input, buffer, length * 3, plan.LittleEndian);
      rgb.Clear();
      for (var i = 0; i < length * 3; ++i) {
        var value = absolute ? buffer[i] : (rgb[i % 3] += buffer[i]);
        if (value >> 12 != 0)
          throw new InvalidDataException($"Kodak RGB sample {value} exceeds 12 bits.");
        samples[at++] = (ushort)value;
      }
    }

    return samples;
  }

  private static ushort[] _YCbCr65000(ReadOnlySpan<byte> payload, Plan plan) {
    var samples = new ushort[plan.Width * plan.Height * 3];
    var input = new Cursor(payload);
    var buffer = new short[392];
    Span<int> y = stackalloc int[4];
    Span<int> rgb = stackalloc int[3];
    for (var row = 0; row < plan.Height; row += 2)
    for (var col = 0; col < plan.Width; col += 128) {
      var length = Math.Min(128, plan.Width - col);
      _Decode65000(ref input, buffer, length * 3, plan.LittleEndian);
      y[1] = y[3] = 0;
      int cb = 0, cr = 0, b = 0;
      for (var i = 0; i < length; i += 2, b += 2) {
        cb += buffer[b + 4];
        cr += buffer[b + 5];
        rgb[1] = -((cb + cr + 2) >> 2);
        rgb[2] = rgb[1] + cb;
        rgb[0] = rgb[1] + cr;
        for (var j = 0; j < 2; ++j)
        for (var k = 0; k < 2; ++k) {
          var value = y[j * 2 + (k ^ 1)] + buffer[b++];
          if (value >> 10 != 0)
            throw new InvalidDataException($"Kodak luma {value} exceeds 10 bits.");
          y[j * 2 + k] = value;
          int r = row + j, x = col + i + k;
          if (r >= plan.Height || x >= plan.Width)
            continue;
          for (var c = 0; c < 3; ++c)
            samples[(r * plan.Width + x) * 3 + c] = _Lookup(plan.Curve, Math.Clamp(value + rgb[c], 0, 0xFFF), 16);
        }
      }
    }

    return samples;
  }

  // ------------------------------------------------------------------------------------------------
  // Older bodies
  // ------------------------------------------------------------------------------------------------

  private static readonly int[] _Dc120Multipliers = [162, 192, 187, 92];
  private static readonly int[] _Dc120Offsets = [0, 636, 424, 212];

  private static ushort[] _Dc120(ReadOnlySpan<byte> payload, Plan plan) {
    if (payload.Length < 848L * plan.Height)
      throw new InvalidDataException("Kodak DC120 sensor data ends early.");
    var samples = new ushort[plan.Width * plan.Height];
    for (var row = 0; row < plan.Height; ++row) {
      var line = payload.Slice(row * 848, 848);
      var shift = row * _Dc120Multipliers[row & 3] + _Dc120Offsets[row & 3];
      for (var col = 0; col < plan.Width; ++col)
        samples[row * plan.Width + col] = line[(col + shift) % 848];
    }

    return samples;
  }

  /// <summary>The DC120's JPEG: bytes swapped in pairs, 848×488 RGB, folded back into two mosaic rows a line.</summary>
  private static ushort[] _Dc120Jpeg(ReadOnlySpan<byte> payload, Plan plan) {
    var swapped = payload.ToArray();
    for (var i = 0; i + 1 < swapped.Length; i += 2)
      (swapped[i], swapped[i + 1]) = (swapped[i + 1], swapped[i]);
    var jpeg = JpegFile.ToRawImage(JpegReader.FromSpan(swapped));
    if (jpeg.Width != plan.Width || jpeg.Height * 2 != plan.Height)
      throw new InvalidDataException($"Kodak DC120 JPEG is {jpeg.Width}×{jpeg.Height}, not {plan.Width}×{plan.Height / 2}.");
    var rgb = PixelConverter.Convert(jpeg, PixelFormat.Rgb24).PixelData;
    var samples = new ushort[plan.Width * plan.Height];
    for (var line = 0; line < jpeg.Height; ++line) {
      var row = line * 2;
      for (var col = 0; col < plan.Width; col += 2) {
        var p = (line * plan.Width + col) * 3;
        var q = p + 3;
        samples[row * plan.Width + col] = (ushort)(rgb[p + 1] << 1);
        samples[(row + 1) * plan.Width + col + 1] = (ushort)(rgb[q + 1] << 1);
        samples[row * plan.Width + col + 1] = (ushort)(rgb[p] + rgb[q]);
        samples[(row + 1) * plan.Width + col] = (ushort)(rgb[p + 2] + rgb[q + 2]);
      }
    }

    return samples;
  }

  /// <summary>The DCS 520C/560C and kin: one lossless JPEG whose rows, components side by side, fill the mosaic
  /// row by row, each sample then expanded through the camera curve.</summary>
  private static ushort[] _LosslessJpeg(ReadOnlySpan<byte> payload, Plan plan) {
    var decoded = LosslessJpegDecoder.Decode(payload.ToArray());
    var count = plan.Width * plan.Height;
    if ((long)decoded.Width * decoded.ComponentCount * decoded.Height < count || decoded.Samples.Length < count)
      throw new InvalidDataException("Kodak lossless JPEG holds fewer samples than the sensor.");
    var samples = new ushort[count];
    for (var i = 0; i < count; ++i)
      samples[i] = plan.Curve?[decoded.Samples[i]] ?? decoded.Samples[i];
    return samples;
  }

  private static ushort[] _Packed12(ReadOnlySpan<byte> payload, Plan plan) {
    var needed = ((long)plan.Width * plan.Height * 12 + 7) / 8;
    if (payload.Length < needed)
      throw new InvalidDataException("Kodak packed sensor data ends early.");
    var samples = new ushort[plan.Width * plan.Height];
    var reader = new RawMsbBitReader(payload);
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = (ushort)reader.Read(12);
    return samples;
  }

  private static ushort[] _EightBit(ReadOnlySpan<byte> payload, Plan plan) {
    if (payload.Length < (long)plan.Width * plan.Height)
      throw new InvalidDataException("Kodak eight-bit sensor data ends early.");
    var samples = new ushort[plan.Width * plan.Height];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = plan.Curve?[payload[i]] ?? payload[i];
    return samples;
  }
}

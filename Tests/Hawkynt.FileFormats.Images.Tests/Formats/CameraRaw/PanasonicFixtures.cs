using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace FileFormat.CameraRaw.Tests;

/// <summary>
/// Builds Panasonic RW2 and old .RAW files around samples chosen by a test, with an encoder for each
/// of the encodings, so that decoding has a known answer and LibRaw can be asked for its own.
/// </summary>
internal static class PanasonicFixtures {

  /// <summary>What the file's directory states besides the strip.</summary>
  internal sealed record Header(int Width, int Height, int RawFormat, int Bits, string Model) {
    public int Cfa { get; init; } = 1;
    public ushort[] Black { get; init; } = [0, 0, 0];
    public ushort[] Linearity { get; init; } = [4095, 4095, 4095];
    public ushort[] Balance { get; init; } = [512, 256, 400];
    public (ushort Top, ushort Left, ushort Bottom, ushort Right)? Borders { get; init; }
    public (ushort Top, ushort Left, ushort Bottom, ushort Right)? Crop { get; init; }
  }

  /// <summary>An RW2 whose strip is named by tag 0x118, as every RW2 camera writes it.</summary>
  internal static byte[] Rw2(Header header, byte[] strip, Action<RawTiffBuilder.Ifd>? more = null) {
    var builder = new RawTiffBuilder(magic: 0x55);
    var ifd = builder.Add();
    _Common(ifd, header);
    ifd.Set(0x0B, new ushort[] { 34316 });
    ifd.Set(0x2D, new ushort[] { (ushort)header.RawFormat });
    ifd.Set(0x117, new uint[] { (uint)strip.Length });
    ifd.Set(0x118, new RawTiffBuilder.Blob(strip));
    more?.Invoke(ifd);
    return builder.Build();
  }

  /// <summary>An old .RAW, whose strip is named by StripOffsets.</summary>
  internal static byte[] Raw(Header header, byte[] strip) {
    var builder = new RawTiffBuilder(magic: 0x55);
    var ifd = builder.Add();
    _Common(ifd, header);
    if (header.RawFormat != 0)
      ifd.Set(0x2D, new ushort[] { (ushort)header.RawFormat });
    ifd.Set(0x111, new RawTiffBuilder.Blob(strip));
    ifd.Set(0x117, new uint[] { (uint)strip.Length });
    return builder.Build();
  }

  private static void _Common(RawTiffBuilder.Ifd ifd, Header header) {
    ifd.Set(0x01, "0450"u8.ToArray());
    ifd.Set(0x02, new ushort[] { (ushort)header.Width });
    ifd.Set(0x03, new ushort[] { (ushort)header.Height });
    var borders = header.Borders ?? (0, 0, (ushort)header.Height, (ushort)header.Width);
    ifd.Set(0x04, new[] { borders.Top });
    ifd.Set(0x05, new[] { borders.Left });
    ifd.Set(0x06, new[] { borders.Bottom });
    ifd.Set(0x07, new[] { borders.Right });
    ifd.Set(0x09, new ushort[] { (ushort)header.Cfa });
    ifd.Set(0x0A, new ushort[] { (ushort)header.Bits });
    for (var c = 0; c < 3; ++c) {
      ifd.Set((ushort)(0x0E + c), new[] { header.Linearity[c] });
      ifd.Set((ushort)(0x1C + c), new[] { header.Black[c] });
      ifd.Set((ushort)(0x24 + c), new[] { header.Balance[c] });
    }
    if (header.Crop is { } crop) {
      ifd.Set(0x2F, new[] { crop.Top });
      ifd.Set(0x30, new[] { crop.Left });
      ifd.Set(0x31, new[] { crop.Bottom });
      ifd.Set(0x32, new[] { crop.Right });
    }
    ifd.Set(0x10F, "Panasonic");
    ifd.Set(0x110, header.Model);
    ifd.Set(0x112, new ushort[] { 1 });
  }

  // ---- sample generators ------------------------------------------------------------------------

  /// <summary>A sensor-like picture: a gradient with noise, between <paramref name="low"/> and <paramref name="high"/>, neighbours of a colour within <paramref name="step"/>.</summary>
  internal static ushort[] Smooth(int width, int height, int low, int high, int step, int seed) {
    var random = new Random(seed);
    var samples = new ushort[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = y * width + x;
        int value;
        if (x < 2)
          value = low + (high - low) * (y * 7 + x * 13) % (high - low + 1) / 2 + random.Next(step);
        else
          value = samples[at - 2] + random.Next(-step / 2, step / 2 + 1);
        samples[at] = (ushort)Math.Clamp(value, low, high);
      }
    return samples;
  }

  // ---- the section split of RawFormat 1-5 -------------------------------------------------------

  /// <summary>Lays out a stream the decoder reads through its 0x4000-byte window as the file stores it.</summary>
  internal static byte[] Split(byte[] logical, int split) {
    var length = (logical.Length + 0x3FFF) / 0x4000 * 0x4000;
    var padded = new byte[length];
    logical.CopyTo(padded, 0);
    var file = new byte[length];
    for (var s = 0; s < length; s += 0x4000) {
      padded.AsSpan(s + split, 0x4000 - split).CopyTo(file.AsSpan(s));
      padded.AsSpan(s, split).CopyTo(file.AsSpan(s + 0x4000 - split));
    }
    return file;
  }

  // ---- RawFormat 4 ------------------------------------------------------------------------------

  /// <summary>
  /// Encodes 12-bit samples (16 or more, so every group's first values carry their high byte) as
  /// RawFormat 4, choosing each triple's shift so that every step lands exactly.
  /// </summary>
  internal static byte[] EncodeV4(ushort[] samples, int width, int height, int split) {
    if (width % 14 != 0)
      throw new ArgumentException("The encoder writes whole 14-pixel groups per row.", nameof(width));

    var logical = new byte[width * height / 14 * 16];
    var block = 0;
    for (var row = 0; row < height; ++row)
      for (var group = 0; group < width / 14; ++group, ++block) {
        var bits = new TopDownBits(logical.AsSpan(block * 16, 16).ToArray());
        var values = samples.AsSpan(row * width + group * 14, 14).ToArray().Select(static v => (int)v).ToArray();
        var prediction = new int[2];
        var shift = 0;
        for (var i = 0; i < 14; ++i) {
          if (i % 3 == 2) {
            shift = _ChooseShift(values, i, prediction, row + group + i);
            bits.Put(shift == 4 ? 3 : shift, 2);
          }

          var v = values[i];
          if (i < 2) {
            if (v >> 4 == 0)
              throw new ArgumentException("A group's first values must be 16 or more.", nameof(samples));
            bits.Put(v >> 4, 8);
            bits.Put(v & 0xF, 4);
          } else
            bits.Put(_Step(prediction[i & 1], v, shift), 8);

          prediction[i & 1] = v;
        }

        bits.Bytes.CopyTo(logical, block * 16);
      }

    return Split(logical, split);
  }

  private static readonly int[] _Shifts = [0, 1, 2, 4];

  private static int _ChooseShift(int[] values, int first, int[] prediction, int rotation) {
    for (var k = 0; k < 4; ++k) {
      var shift = _Shifts[(rotation + k) & 3];
      var p = (int[])prediction.Clone();
      var ok = true;
      for (var i = first; i < Math.Min(first + 3, 14) && ok; ++i) {
        ok = _Step(p[i & 1], values[i], shift) >= 0;
        p[i & 1] = values[i];
      }
      if (ok)
        return shift;
    }
    throw new ArgumentException("No shift reaches these samples; the test picture is too rough for RawFormat 4.");
  }

  private static int _Step(int previous, int value, int shift) {
    if (value == previous)
      return 0;

    var floor = previous - (0x80 << shift);
    if (floor < 0 || shift == 4)
      floor = (int)((uint)floor & ((1u << shift) - 1));
    var difference = value - floor;
    if (difference <= 0 || difference % (1 << shift) != 0 || difference >> shift > 255)
      return -1;
    return difference >> shift;
  }

  /// <summary>Writes fields from the top bit of a 16-byte block down, as RawFormat 4 reads them.</summary>
  private sealed class TopDownBits(byte[] bytes) {
    private int _position = 128;
    public byte[] Bytes => bytes;

    public void Put(int value, int count) {
      if (value < 0 || value >> count != 0)
        throw new ArgumentOutOfRangeException(nameof(value));

      this._position -= count;
      for (var t = 0; t < count; ++t)
        if ((value >> t & 1) != 0)
          bytes[(this._position + t) >> 3] |= (byte)(1 << ((this._position + t) & 7));
    }
  }

  // ---- plain packings (RawFormat 5 and 7) -------------------------------------------------------

  /// <summary>Samples of <paramref name="bits"/> bits packed least significant first into a 16-byte block.</summary>
  internal static void PackLsb(ReadOnlySpan<ushort> pixels, int bits, Span<byte> block) {
    block.Clear();
    var position = 0;
    foreach (var pixel in pixels) {
      for (var t = 0; t < bits; ++t, ++position)
        if ((pixel >> t & 1) != 0)
          block[position >> 3] |= (byte)(1 << (position & 7));
    }
  }

  /// <summary>RawFormat 5: rows of whole blocks, through the section split.</summary>
  internal static byte[] EncodeV5(ushort[] samples, int width, int height, int bits, int split) {
    var perBlock = bits == 12 ? 10 : 9;
    var blocksPerRow = (width + perBlock - 1) / perBlock;
    var logical = new byte[blocksPerRow * 16 * height];
    for (var row = 0; row < height; ++row)
      for (var b = 0; b < blocksPerRow; ++b) {
        var pixels = new ushort[perBlock];
        var count = Math.Min(perBlock, width - b * perBlock);
        samples.AsSpan(row * width + b * perBlock, count).CopyTo(pixels);
        PackLsb(pixels, bits, logical.AsSpan((row * blocksPerRow + b) * 16, 16));
      }
    return Split(logical, split);
  }

  /// <summary>RawFormat 7: blocks end to end.</summary>
  internal static byte[] EncodeV7(ushort[] samples, int bits) {
    var perBlock = bits == 14 ? 9 : 10;
    var strip = new byte[samples.Length / perBlock * 16];
    for (var b = 0; b < samples.Length / perBlock; ++b)
      PackLsb(samples.AsSpan(b * perBlock, perBlock), bits, strip.AsSpan(b * 16, 16));
    return strip;
  }

  // ---- RawFormat 6 ------------------------------------------------------------------------------

  /// <summary>
  /// Encodes samples as RawFormat 6: per block two values stored whole, then per triple a scale and
  /// three scaled steps, every field packed from the block's last byte backwards.
  /// </summary>
  internal static byte[] EncodeV6(ushort[] samples, int width, int bits) {
    var twelve = bits == 12;
    var perBlock = twelve ? 14 : 11;
    if (width % perBlock != 0)
      throw new ArgumentException("Rows must be whole blocks.", nameof(width));

    int[] widths = twelve
      ? [12, 12, 2, 8, 8, 8, 2, 8, 8, 8, 2, 8, 8, 8, 2, 8, 8, 8]
      : [14, 14, 2, 10, 10, 10, 2, 10, 10, 10, 2, 10, 10, 10];
    var unit = twelve ? 0x80 : 0x200;
    var limit = twelve ? 0x800 : 0x2000;
    var fieldMax = twelve ? 255 : 1023;

    var strip = new byte[samples.Length / perBlock * 16];
    for (var b = 0; b < samples.Length / perBlock; ++b) {
      var stored = samples.AsSpan(b * perBlock, perBlock).ToArray().Select(static s => s + 15).ToArray();
      var fields = new List<int>();
      var last = new int[2];
      for (var pixel = 0; pixel < perBlock; ++pixel) {
        if (pixel % 3 == 2) {
          int? chosen = null;
          for (var code = 0; code < 4 && chosen == null; ++code) {
            var scale = code == 3 ? 4 : code;
            var trial = (int[])last.Clone();
            var ok = true;
            for (var k = pixel; k < pixel + 3 && ok; ++k) {
              ok = _V6Field(stored[k], trial[k & 1], unit << scale, 1 << scale, limit, fieldMax) >= 0;
              trial[k & 1] = stored[k];
            }
            if (ok)
              chosen = code;
          }
          var c = chosen ?? throw new ArgumentException("No scale reaches these samples; the test picture is too rough for RawFormat 6.");
          fields.Add(c);
          var s = c == 3 ? 4 : c;
          for (var k = pixel; k < pixel + 3; ++k) {
            fields.Add(_V6Field(stored[k], last[k & 1], unit << s, 1 << s, limit, fieldMax));
            last[k & 1] = stored[k];
          }
          pixel += 2;
          continue;
        }

        if (stored[pixel] >> bits != 0)
          throw new ArgumentException("A sample does not fit its field.", nameof(samples));
        fields.Add(stored[pixel]);
        last[pixel & 1] = stored[pixel];
      }

      // Most significant bit first over the block read back to front.
      var reversed = new byte[16];
      var position = 0;
      for (var f = 0; f < fields.Count; ++f)
        for (var t = widths[f] - 1; t >= 0; --t, ++position)
          if ((fields[f] >> t & 1) != 0)
            reversed[position >> 3] |= (byte)(0x80 >> (position & 7));
      for (var i = 0; i < 16; ++i)
        strip[b * 16 + 15 - i] = reversed[i];
    }

    return strip;
  }

  private static int _V6Field(int value, int last, int pixelBase, int multiplier, int limit, int fieldMax) {
    var target = pixelBase < limit && last > pixelBase ? value - last + pixelBase : value;
    if (target < 0 || target % multiplier != 0 || target / multiplier > fieldMax)
      return -1;
    return target / multiplier;
  }

  // ---- RawFormat 8 ------------------------------------------------------------------------------

  /// <summary>The difference classes' codes as the DC-GH6 states them: (length, code) per class 0–16.</summary>
  internal static readonly (int Length, int Code)[] Gh6Codes = [
    (10, 1022), (11, 2046), (8, 254), (9, 510), (7, 126), (4, 14), (4, 12), (3, 4), (3, 2),
    (2, 0), (3, 3), (3, 5), (4, 13), (5, 30), (6, 62), (12, 4094), (12, 4095),
  ];

  /// <summary>One strip of RawFormat 8: row pairs of 2×2 cells, each sample a class code and its difference bits.</summary>
  internal static byte[] EncodeV8Strip(ushort[] samples, int stride, int left, int top, int width, int height, ushort[] initial) {
    var bits = new List<bool>();
    void Put(int value, int count) {
      for (var t = count - 1; t >= 0; --t)
        bits.Add((value >> t & 1) != 0);
    }

    var lineBase = initial.Select(static v => (int)v).ToArray();
    for (var pair = 0; pair < height / 2; ++pair) {
      var cellBase = (int[])lineBase.Clone();
      for (var cell = 0; cell < width / 2; ++cell) {
        int Sample(int dx, int dy) => samples[(top + pair * 2 + dy) * stride + left + cell * 2 + dx];
        int[] values = [Sample(0, 0), Sample(1, 0), Sample(0, 1), Sample(1, 1)];
        foreach (var slot in (int[])[0, 2, 1, 3]) {
          var difference = values[slot] - cellBase[slot];
          var magnitude = Math.Abs(difference);
          var category = 0;
          while (magnitude >> category != 0)
            ++category;
          Put(Gh6Codes[category].Code, Gh6Codes[category].Length);
          if (category > 0)
            Put(difference > 0 ? difference : difference + (1 << category) - 1, category);
        }
        cellBase = values;
        if (cell == 0)
          lineBase = values;
      }
    }

    var bytes = new byte[(bits.Count + 7) / 8 + 16];
    for (var i = 0; i < bits.Count; ++i)
      if (bits[i])
        bytes[i >> 3] |= (byte)(1 << (i & 7));
    return bytes;
  }

  /// <summary>A RawFormat 8 RW2: the strips laid out one per entry of <paramref name="stripWidths"/> across and of <paramref name="stripHeights"/> down.</summary>
  internal static byte[] Rw2V8(Header header, ushort[] samples, int[] stripWidths, int[] stripHeights, ushort[]? initial = null, Action<RawTiffBuilder.Ifd>? more = null) {
    initial ??= [2048, 2048, 2048, 2048];
    int columns = stripWidths.Length, rows = stripHeights.Length;
    var strips = new List<byte[]>();
    var lefts = new List<int>();
    var widths = new List<int>();
    var heights = new List<int>();
    var top = 0;
    for (var r = 0; r < rows; ++r) {
      var left = 0;
      for (var c = 0; c < columns; ++c) {
        strips.Add(EncodeV8Strip(samples, header.Width, left, top, stripWidths[c], stripHeights[r], initial));
        lefts.Add(left);
        widths.Add(stripWidths[c]);
        heights.Add(stripHeights[r]);
        left += stripWidths[c];
      }
      top += stripHeights[r];
    }

    var all = strips.SelectMany(static s => s).ToArray();
    var relative = new List<long>();
    var at = 0L;
    foreach (var s in strips) {
      relative.Add(at);
      at += s.Length;
    }

    byte[] Build(uint dataOffset) => Rw2(header, all, ifd => {
      ifd.Set(0x39, _Table6x32(Enumerable.Repeat(0x10000u, 6)));
      ifd.Set(0x3A, _Table6x32(Enumerable.Repeat(0u, 6)));
      ifd.Set(0x3B, new ushort[] { 65535 });
      for (var i = 0; i < 4; ++i)
        ifd.Set((ushort)(0x3C + i), new[] { initial[i] });
      ifd.Set(0x40, _Table(17, 70, Gh6Codes.SelectMany(static c => new[] { (ushort)c.Length, (ushort)c.Code })));
      ifd.Set(0x41, _Table(17, 36, Enumerable.Repeat((ushort)0, 17)));
      ifd.Set(0x42, new ushort[] { (ushort)columns });
      ifd.Set(0x43, new ushort[] { (ushort)rows });
      ifd.Set(0x44, _Table32(relative.Select(r => (uint)(dataOffset + r))));
      ifd.Set(0x45, _Table32(lefts.Select(static l => (uint)l)));
      ifd.Set(0x46, _Table32(strips.Select(static s => (uint)(s.Length * 8))));
      ifd.Set(0x47, _Table(strips.Count, 26, widths.Select(static w => (ushort)w)));
      ifd.Set(0x48, _Table(strips.Count, 26, heights.Select(static h => (ushort)h)));
      more?.Invoke(ifd);
    });

    // The strip offsets are absolute, so the file is laid out once to learn where its data lands.
    var draft = Build(0);
    return Build(DataOffset(draft));
  }

  /// <summary>Where tag 0x118 says the data starts.</summary>
  internal static uint DataOffset(byte[] rw2) {
    var ifd = (int)BinaryPrimitives.ReadUInt32LittleEndian(rw2.AsSpan(4));
    var count = BinaryPrimitives.ReadUInt16LittleEndian(rw2.AsSpan(ifd));
    for (var i = 0; i < count; ++i) {
      var entry = ifd + 2 + i * 12;
      if (BinaryPrimitives.ReadUInt16LittleEndian(rw2.AsSpan(entry)) is 0x118 or 0x111)
        return BinaryPrimitives.ReadUInt32LittleEndian(rw2.AsSpan(entry + 8));
    }
    throw new ArgumentException("No strip offset.");
  }

  private static byte[] _Table(int count, int length, IEnumerable<ushort> values) {
    var bytes = new byte[length];
    BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)count);
    var at = 2;
    foreach (var v in values) {
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), v);
      at += 2;
    }
    return bytes;
  }

  private static byte[] _Table32(IEnumerable<uint> values) {
    var list = values.ToArray();
    var bytes = new byte[50];
    BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)list.Length);
    for (var i = 0; i < list.Length; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2 + i * 4), list[i]);
    return bytes;
  }

  private static byte[] _Table6x32(IEnumerable<uint> values) {
    var list = values.ToArray();
    var bytes = new byte[26];
    BinaryPrimitives.WriteUInt16LittleEndian(bytes, 6);
    for (var i = 0; i < 6; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2 + i * 4), list[i]);
    return bytes;
  }

  // ---- old .RAW ---------------------------------------------------------------------------------

  internal static byte[] EncodeUnpacked(ushort[] samples) {
    var strip = new byte[samples.Length * 2];
    for (var i = 0; i < samples.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(strip.AsSpan(i * 2), (ushort)(samples[i] << 4));
    return strip;
  }

  internal static byte[] EncodePacked(ushort[] samples) {
    var strip = new byte[samples.Length / 10 * 16];
    for (var g = 0; g < samples.Length / 10; ++g)
      PackLsb(samples.AsSpan(g * 10, 10), 12, strip.AsSpan(g * 16, 16));
    return strip;
  }
}

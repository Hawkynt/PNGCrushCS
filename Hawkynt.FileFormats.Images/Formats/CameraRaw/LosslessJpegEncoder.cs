using System;
using System.Collections.Generic;

namespace FileFormat.CameraRaw;

/// <summary>Encodes lossless JPEG (ITU-T T.81 process 14, SOF3) with predictor 1, as DNG and raw formats store sensor data.</summary>
/// <remarks>
/// Each sample is predicted from its left neighbour of the same component (from the one above at the
/// start of a row, from 2^(P-1) at the very first), and the difference is coded as a Huffman-coded
/// magnitude category followed by that many raw bits — T.81 H.1.2. Category 16 (a difference of
/// exactly 32768) carries no extra bits. The Huffman table is built for the image from its own
/// category counts with the code-length procedure of T.81 Annex K.2, which also keeps every code
/// within sixteen bits and reserves the all-ones code.
/// <para/>
/// Sourcing: rung 3, ITU-T T.81 (H.1.2 coding, K.2 table generation, B.2 marker syntax).
/// </remarks>
internal static class LosslessJpegEncoder {

  /// <summary>Encodes interleaved samples as one lossless JPEG frame.</summary>
  /// <param name="samples">Row-major samples, <paramref name="components"/> interleaved per pixel.</param>
  /// <param name="width">Frame width in pixels (samples per row divided by components).</param>
  /// <param name="height">Frame height in rows.</param>
  /// <param name="components">Components per pixel, 1 to 4.</param>
  /// <param name="precision">Bits per sample, 2 to 16.</param>
  public static byte[] Encode(ReadOnlySpan<ushort> samples, int width, int height, int components, int precision) {
    if (components is < 1 or > 4)
      throw new ArgumentOutOfRangeException(nameof(components));
    if (precision is < 2 or > 16)
      throw new ArgumentOutOfRangeException(nameof(precision));
    if (samples.Length < width * height * components)
      throw new ArgumentException("Fewer samples than the frame needs.", nameof(samples));

    var categories = new byte[width * height * components];
    var differences = new int[categories.Length];
    var frequencies = new int[257];
    var initial = 1 << (precision - 1);
    var mask = (1 << precision) - 1;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var c = 0; c < components; ++c) {
          var at = (y * width + x) * components + c;
          var predicted = x > 0 ? samples[at - components] : y > 0 ? samples[at - width * components] : initial;
          var difference = ((samples[at] & mask) - predicted) & 0xFFFF;
          if (difference >= 0x8000)
            difference -= 0x10000;

          var category = difference == -32768 ? 16 : _Category(Math.Abs(difference));
          categories[at] = (byte)category;
          differences[at] = difference;
          ++frequencies[category];
        }

    var (bits, values) = _BuildTable(frequencies);
    var codes = _CanonicalCodes(bits, values);

    var output = new List<byte>(categories.Length * 2);
    void Marker(int code) { output.Add(0xFF); output.Add((byte)code); }
    void Word(int value) { output.Add((byte)(value >> 8)); output.Add((byte)value); }

    Marker(0xD8);

    // DHT: one table, class 0, id 0.
    Marker(0xC4);
    Word(2 + 1 + 16 + values.Count);
    output.Add(0x00);
    for (var i = 1; i <= 16; ++i)
      output.Add((byte)bits[i]);
    foreach (var v in values)
      output.Add((byte)v);

    // SOF3
    Marker(0xC3);
    Word(8 + 3 * components);
    output.Add((byte)precision);
    Word(height);
    Word(width);
    output.Add((byte)components);
    for (var c = 0; c < components; ++c) {
      output.Add((byte)(c + 1));
      output.Add(0x11);
      output.Add(0);
    }

    // SOS: predictor 1, no point transform.
    Marker(0xDA);
    Word(6 + 2 * components);
    output.Add((byte)components);
    for (var c = 0; c < components; ++c) {
      output.Add((byte)(c + 1));
      output.Add(0x00);
    }
    output.Add(1);
    output.Add(0);
    output.Add(0);

    var writer = new BitWriter(output);
    for (var i = 0; i < categories.Length; ++i) {
      var category = categories[i];
      var (code, length) = codes[category];
      writer.Write(code, length);
      if (category is 0 or 16)
        continue;

      var difference = differences[i];
      var extra = difference < 0 ? difference - 1 : difference;
      writer.Write(extra & ((1 << category) - 1), category);
    }

    writer.Flush();
    Marker(0xD9);
    return output.ToArray();
  }

  private static int _Category(int magnitude) {
    var category = 0;
    while (magnitude > 0) {
      ++category;
      magnitude >>= 1;
    }
    return category;
  }

  /// <summary>T.81 Annex K.2: code lengths from frequencies, limited to 16 bits, all-ones code reserved.</summary>
  private static (int[] Bits, List<int> Values) _BuildTable(int[] frequencies) {
    var freq = new long[257];
    for (var i = 0; i < 256; ++i)
      freq[i] = frequencies[i];
    freq[256] = 1; // the reserved symbol, so no real code is all ones

    var codeSize = new int[257];
    var others = new int[257];
    Array.Fill(others, -1);

    while (true) {
      int v1 = -1, v2 = -1;
      for (var i = 0; i < 257; ++i)
        if (freq[i] > 0 && (v1 < 0 || freq[i] <= freq[v1]))
          v1 = i;
      for (var i = 0; i < 257; ++i)
        if (freq[i] > 0 && i != v1 && (v2 < 0 || freq[i] <= freq[v2]))
          v2 = i;
      if (v2 < 0)
        break;

      freq[v1] += freq[v2];
      freq[v2] = 0;
      ++codeSize[v1];
      while (others[v1] >= 0) {
        v1 = others[v1];
        ++codeSize[v1];
      }
      others[v1] = v2;
      ++codeSize[v2];
      while (others[v2] >= 0) {
        v2 = others[v2];
        ++codeSize[v2];
      }
    }

    var bits = new int[33];
    for (var i = 0; i < 257; ++i)
      if (codeSize[i] > 0)
        ++bits[codeSize[i]];

    // K.2 adjust_bits: no code longer than 16.
    for (var i = 32; i > 16; --i)
      while (bits[i] > 0) {
        var j = i - 2;
        while (bits[j] == 0)
          --j;
        bits[i] -= 2;
        ++bits[i - 1];
        bits[j + 1] += 2;
        --bits[j];
      }

    // Remove the reserved symbol from the longest length.
    var longest = 16;
    while (bits[longest] == 0)
      --longest;
    --bits[longest];

    var values = new List<int>();
    for (var length = 1; length <= 32; ++length)
      for (var symbol = 0; symbol < 256; ++symbol)
        if (codeSize[symbol] == length)
          values.Add(symbol);

    // Code sizes were adjusted wholesale by count; reassign the sorted symbols to the adjusted counts.
    var result = new int[17];
    Array.Copy(bits, result, 17);
    return (result, values);
  }

  private static (int Code, int Length)[] _CanonicalCodes(int[] bits, List<int> values) {
    var codes = new (int, int)[257];
    var code = 0;
    var k = 0;
    for (var length = 1; length <= 16; ++length) {
      for (var i = 0; i < bits[length]; ++i)
        codes[values[k++]] = (code++, length);
      code <<= 1;
    }
    return codes;
  }

  /// <summary>Writes bits most significant first, stuffing a zero after every 0xFF byte.</summary>
  private sealed class BitWriter(List<byte> output) {
    private uint _buffer;
    private int _count;

    public void Write(int value, int length) {
      for (var i = length - 1; i >= 0; --i) {
        this._buffer = (this._buffer << 1) | (uint)((value >> i) & 1);
        if (++this._count == 8)
          this._Emit();
      }
    }

    public void Flush() {
      while (this._count != 0)
        this.Write(1, 1);
    }

    private void _Emit() {
      var b = (byte)this._buffer;
      output.Add(b);
      if (b == 0xFF)
        output.Add(0);
      this._buffer = 0;
      this._count = 0;
    }
  }
}

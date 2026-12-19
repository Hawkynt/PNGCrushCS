using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>
/// Kodak's own sensor encodings: the 65000 block-difference code of the DCS and ProBack bodies with
/// its RGB and YCbCr variants, the 262 chessboard predictor, the DC120's rotated rows, and the plain
/// 8-bit and packed 12-bit layouts the TIFF tags alone do not describe.
/// </summary>
/// <remarks>
/// Converted from LibRaw's <c>kodak_decoders.cpp</c> and <c>generic.cpp</c> (LGPL-2.1). Every reader
/// here works on the whole file and starts at an absolute offset, and every byte it takes is checked
/// against the end of the file, so a truncated capture is refused instead of read as zeros.
/// </remarks>
internal static class KodakDecompressors {

  /// <summary>A byte cursor over the file that refuses to read past its end.</summary>
  private ref struct Cursor(ReadOnlySpan<byte> data, int position, bool littleEndian) {
    private readonly ReadOnlySpan<byte> _data = data;
    private readonly bool _littleEndian = littleEndian;

    public int Position = position;

    public int Byte() {
      if ((uint)this.Position >= (uint)this._data.Length)
        throw new InvalidDataException("Kodak sensor data ends before the picture is complete.");
      return this._data[this.Position++];
    }

    public ushort Short() {
      var first = this.Byte();
      var second = this.Byte();
      return (ushort)(this._littleEndian ? first | (second << 8) : (first << 8) | second);
    }
  }

  /// <summary>
  /// One block of the 65000 code: <paramref name="count"/> signed differences, or raw 12-bit values
  /// where the block's length nibbles are out of range.
  /// </summary>
  /// <returns>True where the block held absolute values rather than differences.</returns>
  private static bool _Block65000(scoped ref Cursor cursor, scoped Span<short> output, int count) {
    Span<byte> lengths = stackalloc byte[768];
    var start = cursor.Position;
    count = (count + 3) & -4;
    for (var i = 0; i < count; i += 2) {
      var pair = cursor.Byte();
      lengths[i] = (byte)(pair & 15);
      lengths[i + 1] = (byte)(pair >> 4);
      if (lengths[i] <= 12 && lengths[i + 1] <= 12)
        continue;

      // A nibble above twelve marks a block stored as six 12-bit words per eight samples: the top
      // nibbles of the six words make the first two samples, the low twelve bits the other six.
      cursor.Position = start;
      Span<ushort> words = stackalloc ushort[6];
      for (var at = 0; at < count; at += 8) {
        for (var j = 0; j < 6; ++j)
          words[j] = cursor.Short();
        output[at] = (short)((words[0] >> 12 << 8) | (words[2] >> 12 << 4) | (words[4] >> 12));
        output[at + 1] = (short)((words[1] >> 12 << 8) | (words[3] >> 12 << 4) | (words[5] >> 12));
        for (var j = 0; j < 6; ++j)
          output[at + 2 + j] = (short)(words[j] & 0xfff);
      }

      return true;
    }

    long buffer = 0;
    var bits = 0;
    if ((count & 7) == 4) {
      buffer = cursor.Byte() << 8;
      buffer += cursor.Byte();
      bits = 16;
    }

    for (var i = 0; i < count; ++i) {
      int length = lengths[i];
      if (bits < length) {
        // Four bytes as two big-endian words, consumed from the least significant bit.
        for (var j = 0; j < 32; j += 8)
          buffer += (long)cursor.Byte() << (bits + (j ^ 8));
        bits += 32;
      }

      var difference = (int)(buffer & (0xffff >> (16 - length)));
      buffer >>= length;
      bits -= length;
      if (length > 0 && (difference & (1 << (length - 1))) == 0)
        difference -= (1 << length) - 1;
      output[i] = (short)difference;
    }

    return false;
  }

  /// <summary>Kodak compression 65000 over a colour-filter mosaic (DCS Pro, DCS 7x0, ProBack).</summary>
  public static ushort[] Decode65000(ReadOnlySpan<byte> data, int offset, int width, int height, bool littleEndian, ushort[] curve) {
    _Require(data, offset, (long)width * height / 2, "Kodak 65000");
    var samples = new ushort[width * height];
    var cursor = new Cursor(data, offset, littleEndian);
    Span<short> block = stackalloc short[272];
    Span<int> predictor = stackalloc int[2];
    for (var row = 0; row < height; ++row)
      for (var column = 0; column < width; column += 256) {
        predictor.Clear();
        var length = Math.Min(256, width - column);
        var absolute = _Block65000(ref cursor, block, length);
        for (var i = 0; i < length; ++i) {
          var index = absolute ? block[i] : (predictor[i & 1] += block[i]);
          // LibRaw leaves a sample it cannot look up at zero and carries on; so does this.
          if (index is >= 0 and < 0xffff)
            samples[row * width + column + i] = curve[index];
        }
      }

    return samples;
  }

  /// <summary>Kodak compression 65000 with photometric RGB: three interleaved difference channels.</summary>
  public static ushort[] DecodeRgb(ReadOnlySpan<byte> data, int offset, int width, int height, bool littleEndian) {
    _Require(data, offset, (long)width * height * 3 / 2, "Kodak 65000 RGB");
    var samples = new ushort[width * height * 3];
    var cursor = new Cursor(data, offset, littleEndian);
    Span<short> block = stackalloc short[768];
    Span<int> sums = stackalloc int[3];
    var at = 0;
    for (var row = 0; row < height; ++row)
      for (var column = 0; column < width; column += 256) {
        var length = Math.Min(256, width - column);
        var absolute = _Block65000(ref cursor, block, length * 3);
        sums.Clear();
        var b = 0;
        for (var i = 0; i < length; ++i)
          for (var c = 0; c < 3; ++c)
            samples[at++] = (ushort)(absolute ? block[b++] : (sums[c] += block[b++]));
      }

    return samples;
  }

  /// <summary>
  /// Kodak compression 65000 with photometric YCbCr: 2×2 luma differences sharing one chroma pair,
  /// turned back into RGB through the linearisation curve.
  /// </summary>
  public static ushort[] DecodeYCbCr(ReadOnlySpan<byte> data, int offset, int width, int height, bool littleEndian, ushort[] curve) {
    _Require(data, offset, (long)width * height * 3 / 8, "Kodak 65000 YCbCr");
    var samples = new ushort[width * height * 3];
    var cursor = new Cursor(data, offset, littleEndian);
    Span<short> block = stackalloc short[384];
    Span<int> luma = stackalloc int[4];
    Span<int> rgb = stackalloc int[3];
    for (var row = 0; row < height; row += 2)
      for (var column = 0; column < width; column += 128) {
        var length = Math.Min(128, width - column);
        _Block65000(ref cursor, block, length * 3);
        luma[1] = luma[3] = 0;
        int cb = 0, cr = 0;
        var b = 0;
        for (var i = 0; i < length; i += 2, b += 2) {
          cb += block[b + 4];
          cr += block[b + 5];
          rgb[1] = -((cb + cr + 2) >> 2);
          rgb[2] = rgb[1] + cb;
          rgb[0] = rgb[1] + cr;
          for (var j = 0; j < 2; ++j)
            for (var k = 0; k < 2; ++k) {
              var y = luma[j * 2 + k] = luma[j * 2 + (k ^ 1)] + block[b++];
              var x = column + i + k;
              if (row + j >= height || x >= width)
                continue;
              var pixel = ((row + j) * width + x) * 3;
              for (var c = 0; c < 3; ++c)
                samples[pixel + c] = curve[Math.Clamp(y + rgb[c], 0, 0xfff)];
            }
        }
      }

    return samples;
  }

  // The two Huffman tables of compression 262: code-length counts for lengths 1 to 16, then the
  // ten difference categories in code order. The first serves the even chessboard squares.
  private static readonly byte[][] _Tree262 = [
    [0, 1, 5, 1, 1, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9],
    [0, 3, 1, 1, 1, 1, 1, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9],
  ];

  /// <summary>A lookup of <c>1 &lt;&lt; Bits</c> entries, each the code length over the symbol.</summary>
  private sealed record Huffman(int Bits, ushort[] Lookup);

  private static Huffman _Huffman(byte[] source) {
    var longest = 16;
    while (longest > 0 && source[longest - 1] == 0)
      --longest;

    var lookup = new ushort[1 << longest];
    var at = 0;
    var symbol = 16;
    for (var length = 1; length <= longest; ++length)
      for (var i = 0; i < source[length - 1]; ++i, ++symbol)
        for (var j = 0; j < 1 << (longest - length) && at < lookup.Length; ++j)
          lookup[at++] = (ushort)((length << 8) | source[symbol]);
    return new(longest, lookup);
  }

  /// <summary>Kodak compression 262: 8-bit samples predicted across the chessboard, 32 rows per strip.</summary>
  public static ushort[] Decode262(ReadOnlySpan<byte> data, int offset, int width, int height, ushort[] curve) {
    var strips = (height + 63) >> 5;
    _Require(data, offset, strips * 4L, "Kodak 262 strip table");
    if ((long)width * height > (data.Length - (long)offset) * 4L)
      throw new InvalidDataException("Kodak 262 sensor data is too short for the stated geometry.");

    var tables = new[] { _Huffman(_Tree262[0]), _Huffman(_Tree262[1]) };
    var starts = new int[strips];
    for (var i = 0; i < strips; ++i) {
      var at = offset + i * 4;
      starts[i] = (data[at] << 24) | (data[at + 1] << 16) | (data[at + 2] << 8) | data[at + 3];
    }

    var samples = new ushort[width * height];
    var pixels = new byte[width * 32];
    var reader = new RawMsbBitReader(ReadOnlySpan<byte>.Empty);
    var position = 0;
    for (var row = 0; row < height; ++row) {
      if ((row & 31) == 0) {
        var start = starts[row >> 5];
        if (start < 0 || start >= data.Length)
          throw new InvalidDataException("A Kodak 262 strip starts outside the file.");
        reader = new(data[start..]);
        position = 0;
      }

      for (var column = 0; column < width; ++column) {
        var odd = (row + column) & 1;
        var first = odd != 0 ? position - 2 : position - width - 1;
        var second = odd != 0 ? position - 2 * width : position - width + 1;
        if (column <= odd)
          first = -1;
        if (first < 0)
          first = second;
        if (second < 0)
          second = first;
        if (first < 0 && column > 1)
          first = second = position - 2;
        var prediction = first < 0 ? 0 : (pixels[first] + pixels[second]) >> 1;

        var table = tables[odd];
        var entry = table.Lookup[reader.Peek(table.Bits)];
        reader.Consume(entry >> 8);
        var category = entry & 0xff;
        var difference = 0;
        if (category > 0) {
          difference = reader.Read(category);
          if ((difference & (1 << (category - 1))) == 0)
            difference -= (1 << category) - 1;
        }

        var value = prediction + difference;
        if (value >> 8 != 0)
          throw new InvalidDataException("A Kodak 262 sample leaves the 8-bit range.");
        pixels[position++] = (byte)value;
        samples[row * width + column] = curve[value];
      }
    }

    return samples;
  }

  private static readonly int[] _Dc120Multiplier = [162, 192, 187, 92];
  private static readonly int[] _Dc120Addend = [0, 636, 424, 212];

  /// <summary>The DC120's uncompressed 848-byte rows, each rotated by a row-dependent amount.</summary>
  public static ushort[] DecodeDc120(ReadOnlySpan<byte> data, int offset, int width, int height) {
    const int stride = 848;
    _Require(data, offset, (long)stride * height, "Kodak DC120");
    var samples = new ushort[width * height];
    for (var row = 0; row < height; ++row) {
      var line = data.Slice(offset + row * stride, stride);
      var shift = row * _Dc120Multiplier[row & 3] + _Dc120Addend[row & 3];
      for (var column = 0; column < width; ++column)
        samples[row * width + column] = line[(column + shift) % stride];
    }

    return samples;
  }

  /// <summary>8-bit samples, one byte each, through the linearisation curve (DCS 4x0, EOS DCS).</summary>
  public static ushort[] DecodeEightBit(ReadOnlySpan<byte> data, int offset, int width, int height, ushort[] curve) {
    _Require(data, offset, (long)width * height, "Kodak 8-bit");
    var samples = new ushort[width * height];
    var source = data.Slice(offset, samples.Length);
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = curve[source[i]];
    return samples;
  }

  /// <summary>12-bit samples packed most significant bit first without row padding (EasyShare, P series).</summary>
  public static ushort[] DecodePacked12(ReadOnlySpan<byte> data, int offset, int width, int height) {
    if ((width & 1) != 0)
      throw new InvalidDataException("Kodak packed 12-bit rows must hold an even number of samples.");
    _Require(data, offset, (long)width * height * 3 / 2, "Kodak packed 12-bit");
    var samples = new ushort[width * height];
    var at = offset;
    for (var i = 0; i < samples.Length; i += 2, at += 3) {
      samples[i] = (ushort)((data[at] << 4) | (data[at + 1] >> 4));
      samples[i + 1] = (ushort)(((data[at + 1] & 15) << 8) | data[at + 2]);
    }

    return samples;
  }

  /// <summary>
  /// The DC120's JPEG mode: a byte-swapped baseline JPEG of half the rows, whose three channels hold
  /// the two greens and the summed red and blue pairs of each 2×2 cell.
  /// </summary>
  /// <param name="rgb">The decoded JPEG, <paramref name="width"/> × <paramref name="height"/>/2 RGB24.</param>
  public static ushort[] FromKodakJpeg(ReadOnlySpan<byte> rgb, int width, int height) {
    if (rgb.Length < width * (height / 2) * 3)
      throw new InvalidDataException("The Kodak JPEG does not cover the sensor.");
    var samples = new ushort[width * height];
    for (var line = 0; line < height / 2; ++line) {
      var row = line * 2;
      var pixel = rgb.Slice(line * width * 3, width * 3);
      for (var column = 0; column + 1 < width; column += 2) {
        samples[row * width + column] = (ushort)(pixel[column * 3 + 1] << 1);
        samples[(row + 1) * width + column + 1] = (ushort)(pixel[(column + 1) * 3 + 1] << 1);
        samples[row * width + column + 1] = (ushort)(pixel[column * 3] + pixel[(column + 1) * 3]);
        samples[(row + 1) * width + column] = (ushort)(pixel[column * 3 + 2] + pixel[(column + 1) * 3 + 2]);
      }
    }

    return samples;
  }

  /// <summary>Refuses a payload that cannot hold the least the codec needs, before anything is allocated.</summary>
  private static void _Require(ReadOnlySpan<byte> data, int offset, long minimum, string codec) {
    if (offset < 0 || offset > data.Length || data.Length - (long)offset < minimum)
      throw new InvalidDataException($"{codec} sensor data is truncated or lies outside the file.");
  }
}

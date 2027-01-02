using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;

namespace FileFormat.Codecs.Qb3;

/// <summary>Unpacks QB3, Esri's lossless packing of whole numbers, as tiles of a Meta Raster Format file have it.</summary>
/// <remarks>
/// Converted from Esri's QB3 library (QB3decode.cpp, QB3decode.h and bitstream.h, version 2.1.2), Apache License 2.0.
/// <para/>
/// A picture is cut into blocks of 4 x 4 pixels. Each sample is the difference from the one before it along a curve, with
/// the sign in the lowest bit, and a block states its rung: the highest bit any of its sixteen numbers needs. Blocks whose
/// numbers share a factor or are only a few different ones have shorter forms.
/// </remarks>
internal static class Qb3Decoder {

  private const int _SIDE = 4;
  private const int _GROUP = _SIDE * _SIDE;
  private const int _HEADER_SIZE = 11;
  private const int _MOST_BANDS = 16;
  private const int _STORED = 255;
  private const int _FASTEST = 8;
  private const ulong _Z_CURVE = 0x0145236789cdabef;
  private const ulong _HILBERT_CURVE = 0x01548cd9aefb7623;

  /// <summary>What the header and the chunks after it say.</summary>
  private sealed record _Header(int Width, int Height, int Bands, int Type, int Mode) {
    public ulong Factor { get; set; } = 1;
    public ulong Order { get; set; } = Mode < 4 ? _Z_CURVE : _HILBERT_CURVE;
    public int[] Core { get; } = _Identity(Bands);
    public int SampleSize => 1 << (this.Type >> 1);
    public bool IsSigned => (this.Type & 1) != 0;
    public bool HasRuns => this.Mode is 2 or 3 or 6 or 7;
  }

  /// <summary>Whether bytes start as QB3 does.</summary>
  public static bool IsQb3(ReadOnlySpan<byte> data) => data.StartsWith((ReadOnlySpan<byte>)[(byte)'Q', (byte)'B', (byte)'3', 0x80]);

  /// <summary>Unpacks a picture whose size and type the caller knows already.</summary>
  /// <param name="data">The packed bytes.</param>
  /// <param name="width">Columns expected.</param>
  /// <param name="height">Rows expected.</param>
  /// <param name="bands">Samples a pixel expected.</param>
  /// <param name="sampleSize">Bytes a sample expected.</param>
  /// <returns>Little-endian samples, band by band within a pixel, row after row.</returns>
  /// <exception cref="InvalidDataException">The data is no QB3, is damaged, or holds another picture.</exception>
  public static byte[] Decode(ReadOnlySpan<byte> data, int width, int height, int bands, int sampleSize) {
    var header = _ReadHeader(data, out var start);
    if (header.Width != width || header.Height != height || header.Bands != bands || header.SampleSize != sampleSize)
      throw new InvalidDataException($"The QB3 data is {header.Width}x{header.Height} in {header.Bands} band(s) of {header.SampleSize} byte(s) where {width}x{height} in {bands} of {sampleSize} were expected.");

    var size = checked(width * height * bands * sampleSize);
    data = data[start..];
    if (header.Mode == _STORED)
      return data.Length == size ? data.ToArray() : throw new InvalidDataException($"The stored QB3 data has {data.Length} bytes instead of {size}.");

    if (width * height < _GROUP)
      throw new InvalidDataException("QB3 pictures of fewer than 16 pixels are stored, not packed.");

    var source = header.HasRuns ? _UnpackRuns(data, size) : data.ToArray();
    var samples = width >= _SIDE && height >= _SIDE ? _DecodeBlocks(source, header, width, height) : _DecodeNarrow(source, header);
    return _ToBytes(samples, header);
  }

  private static _Header _ReadHeader(ReadOnlySpan<byte> data, out int at) {
    if (data.Length < _HEADER_SIZE + 4 || !IsQb3(data))
      throw new InvalidDataException("This is no QB3 data.");

    var header = new _Header(BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) + 1, BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) + 1, data[8] + 1, data[9], data[10]);
    if (header.Bands > _MOST_BANDS || header.Type > 7 || header.Mode is > _FASTEST and not _STORED)
      throw new InvalidDataException($"QB3 data of {header.Bands} bands, type {header.Type} and mode {header.Mode} is unknown.");

    for (at = _HEADER_SIZE; at + 2 < data.Length;) {
      var (first, second) = ((char)data[at], (char)data[at + 1]);
      if ((first, second) == ('D', 'T')) {
        at += 2;
        return header;
      }

      if (at + 4 > data.Length)
        break;

      var length = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 2)..]);
      at += 4;
      if (length > data.Length - at)
        break;

      var content = data.Slice(at, length);
      at += length;
      switch (first, second) {
        case ('Q', 'V') when length is >= 1 and <= 4:
          header.Factor = 0;
          for (var i = length - 1; i >= 0; --i)
            header.Factor = header.Factor << 8 | content[i];

          if (header.Factor < 2 || header.Factor > _Highest(header))
            throw new InvalidDataException($"The QB3 data states a factor of {header.Factor}, which its samples cannot have.");
          break;
        case ('C', 'B') when length == header.Bands:
          for (var i = 0; i < length; ++i)
            header.Core[i] = content[i] < header.Bands ? content[i] : throw new InvalidDataException("The QB3 data names a band it does not have.");
          break;
        case ('S', 'C') when length == 8 && header.Mode is >= 4 and not _STORED:
          header.Order = BinaryPrimitives.ReadUInt64LittleEndian(content);
          var seen = 0;
          for (var i = 0; i < _GROUP; ++i)
            seen |= 1 << (int)(header.Order >> (i * 4) & 15);

          if (seen != 0xffff)
            throw new InvalidDataException("The order of the pixels in a QB3 block leaves some out.");
          break;
        default:
          // Chunks in small letters can be passed over.
          if (!char.IsAsciiLetterLower(first))
            throw new InvalidDataException("The QB3 data has a damaged or unknown chunk.");
          break;
      }
    }

    throw new InvalidDataException("The QB3 data ends before its samples.");
  }

  private static ulong _Highest(_Header header) => ulong.MaxValue >> (64 - header.SampleSize * 8 + (header.IsSigned ? 1 : 0));

  private static int[] _Identity(int count) {
    var result = new int[count];
    for (var i = 0; i < count; ++i)
      result[i] = i;

    return result;
  }

  /// <summary>Two bytes of 255 start a run: with a third, two bytes of 255; with any other, that many zeros and four.</summary>
  private static byte[] _UnpackRuns(ReadOnlySpan<byte> source, int largest) {
    var result = new MemoryStream(source.Length);
    Span<byte> zeros = stackalloc byte[258];
    zeros.Clear();
    for (var i = 0; i < source.Length;) {
      if (i >= source.Length - 2 || source[i] != 255 || source[i + 1] != 255) {
        result.WriteByte(source[i++]);
        continue;
      }

      if (source[i + 2] == 255)
        result.Write(source.Slice(i, 2));
      else
        result.Write(zeros[..(4 + source[i + 2])]);

      i += 3;
      if (result.Length > largest)
        throw new InvalidDataException("The runs of the QB3 data unpack to more than the picture has.");
    }

    return result.ToArray();
  }

  /// <summary>A picture less than four pixels wide or high: its pixels are packed in blocks one after another.</summary>
  private static ulong[] _DecodeNarrow(byte[] source, _Header header) {
    var (width, height, bands) = (header.Width, header.Height, header.Bands);
    var groups = (width * height + _GROUP - 1) / _GROUP;
    var packed = width < _SIDE ? _DecodeBlocks(source, header, _SIDE, groups * _SIDE) : _DecodeBlocks(source, header, groups * _SIDE, _SIDE);
    if (width < _SIDE)
      return packed[..(width * height * bands)];

    var result = new ulong[width * height * bands];
    var at = 0;
    for (var x = 0; x < width; ++x)
      for (var y = 0; y < height; ++y, at += bands)
        packed.AsSpan(at, bands).CopyTo(result.AsSpan((y * width + x) * bands));

    return result;
  }

  /// <summary>The bits of the data, lowest first. Beyond the end there are only zeros.</summary>
  private struct _Bits(byte[] data) {
    private readonly byte[] _data = data;
    private readonly long _length = data.Length * 8L;
    private long _position;

    public readonly long Left => this._length - this._position;

    /// <summary>The next 64 bits.</summary>
    public readonly ulong Peek() {
      var at = (int)(this._position >> 3);
      var shift = (int)(this._position & 7);
      if (at + 9 <= this._data.Length) {
        var low = BinaryPrimitives.ReadUInt64LittleEndian(this._data.AsSpan(at)) >> shift;
        return shift == 0 ? low : low | (ulong)this._data[at + 8] << (64 - shift);
      }

      UInt128 rest = 0;
      for (var i = this._data.Length - 1; i >= at; --i)
        rest = rest << 8 | this._data[i];

      return (ulong)(rest >> shift);
    }

    public void Skip(int count) => this._position = Math.Min(this._position + count, this._length);

    public bool Flag() {
      var result = (this.Peek() & 1) != 0;
      this.Skip(1);
      return result;
    }
  }

  private static ulong[] _DecodeBlocks(byte[] source, _Header header, int width, int height) {
    var bands = header.Bands;
    var mask = ulong.MaxValue >> (64 - header.SampleSize * 8);
    var (rungs, table) = header.SampleSize switch {
      1 => (8, Qb3Tables.Switch8),
      2 => (16, Qb3Tables.Switch16),
      4 => (32, Qb3Tables.Switch32),
      _ => (64, Qb3Tables.Switch64),
    };
    var stride = width * bands;
    Span<int> offsets = stackalloc int[_GROUP];
    for (var i = 0; i < _GROUP; ++i) {
      var place = (int)(header.Order >> ((_GROUP - 1 - i) * 4) & 15);
      offsets[i] = (place >> 2) * stride + (place & 3) * bands;
    }

    var result = new ulong[checked(stride * height)];
    var previous = new ulong[bands];
    var factors = new ulong[bands];
    var bandRungs = new int[bands];
    Span<ulong> group = stackalloc ulong[_GROUP];
    Span<ulong> values = stackalloc ulong[_GROUP / 2];
    var bits = new _Bits(source);
    var isFastest = header.Mode == _FASTEST;

    // A block that would reach beyond the last column or row is moved back until it ends there.
    for (var top = 0; top < height; top += _SIDE) {
      top = Math.Min(top, height - _SIDE);
      for (var left = 0; left < width; left += _SIDE) {
        left = Math.Min(left, width - _SIDE);
        for (var band = 0; band < bands; ++band) {
          var change = 0;
          var isSignal = false;
          if (bits.Flag()) {
            change = _ReadChange(ref bits, table);
            isSignal = change == 0 && !isFastest;
          }

          if (!isSignal) {
            var rung = bandRungs[band] = (bandRungs[band] + change) & (rungs - 1);
            _ReadGroup(ref bits, rung, group, !isFastest);
          } else
            _ReadSpecial(ref bits, table, rungs, mask, ref bandRungs[band], ref factors[band], group, values);

          var value = previous[band];
          var at = top * stride + left * bands + band;
          for (var i = 0; i < _GROUP; ++i) {
            var coded = group[i];
            value = value + (coded >> 1 ^ (0 - (coded & 1))) & mask;
            result[at + offsets[i]] = value;
          }

          previous[band] = value;
        }
      }

      for (var y = top; y < top + _SIDE; ++y)
        for (var band = 0; band < bands; ++band)
          if (header.Core[band] is var core && core != band)
            for (int x = 0, at = y * stride; x < width; ++x, at += bands)
              result[at + band] = result[at + band] + result[at + core] & mask;
    }

    return bits.Left > 7 ? throw new InvalidDataException("The QB3 data has more in it than the picture.") : result;
  }

  /// <summary>Reads by how much the rung changes, 0 for the signal of a special block.</summary>
  private static int _ReadChange(ref _Bits bits, ushort[] table) {
    var entry = table[(int)bits.Peek() & (table.Length - 1)];
    bits.Skip((entry >> 12) - 1);
    return entry & 0xfff;
  }

  /// <summary>Reads one number. Up to rung 7 the two numbers in the middle have changed places, in the lowest only in groups.</summary>
  private static ulong _ReadNumber(ref _Bits bits, int rung, int firstSwapped) {
    var ahead = bits.Peek();
    if (rung == 0) {
      bits.Skip(1);
      return ahead & 1;
    }

    var top = 1UL << rung;
    ulong number;
    if ((ahead & 1) == 0) {
      bits.Skip(rung);
      number = (ahead & top - 1) >> 1;
    } else if ((ahead & 2) == 0) {
      bits.Skip(rung + 1);
      number = ahead >> 2 & (top >> 1) - 1 | top >> 1;
    } else {
      // The longest number of all takes 65 bits.
      bits.Skip(Math.Min(rung + 2, 64));
      number = ahead >> 2 & top - 1 | top;
      if (rung == 63 && bits.Flag())
        number |= 1UL << 62;
    }

    return rung >= firstSwapped && rung <= 7 ? number == top ? top - 1 : number == top - 1 ? top : number : number;
  }

  /// <summary>Reads the sixteen numbers of a block.</summary>
  /// <param name="bits">The data.</param>
  /// <param name="rung">The highest bit any of them has.</param>
  /// <param name="group">Where they go.</param>
  /// <param name="hasStep">
  /// Whether the last one with the highest bit had it taken away, where those that have it all come first.
  /// </param>
  private static void _ReadGroup(ref _Bits bits, int rung, Span<ulong> group, bool hasStep) {
    if (rung == 0) {
      if (!bits.Flag()) {
        group.Clear();
        return;
      }

      var ahead = bits.Peek();
      for (var i = 0; i < _GROUP; ++i)
        group[i] = ahead >> i & 1;

      bits.Skip(_GROUP);
      return;
    }

    var without = 0u;
    for (var i = 0; i < _GROUP; ++i) {
      group[i] = _ReadNumber(ref bits, rung, 1);
      without = without << 1 | (uint)(~(group[i] >> rung) & 1);
    }

    if (hasStep && without != 0 && (without & without + 1) == 0)
      group[_GROUP - 1 - BitOperations.Log2(without)] ^= 1UL << rung;
  }

  /// <summary>Reads a block whose numbers share a factor, or one that lists its few different numbers.</summary>
  private static void _ReadSpecial(ref _Bits bits, ushort[] table, int rungs, ulong mask, ref int bandRung, ref ulong bandFactor, Span<ulong> group, Span<ulong> values) {
    var rung = (bandRung + _ReadChange(ref bits, table)) & (rungs - 1);
    if (rung == rungs - 1) {
      bandRung = (bandRung + _ReadChange(ref bits, table)) & (rungs - 1);
      if (bandRung == 63)
        throw new InvalidDataException("A QB3 block lists numbers of more bits than there are.");

      var last = 0;
      for (var i = 0; i < _GROUP; ++i) {
        group[i] = _ReadNumber(ref bits, 2, 3);
        last = Math.Max(last, (int)group[i]);
      }

      for (var i = 0; i <= last; ++i)
        values[i] = _ReadNumber(ref bits, bandRung, 3) & mask;
      for (var i = 0; i < _GROUP; ++i)
        group[i] = values[(int)group[i]];

      return;
    }

    if (bits.Flag()) {
      if (bits.Flag()) {
        var factorRung = (rung + _ReadChange(ref bits, table)) & (rungs - 1);
        if (factorRung == rung || factorRung == 0)
          throw new InvalidDataException($"A QB3 block states the size of its factor wrongly: {rung} {factorRung}.");

        bandFactor = _ReadNumber(ref bits, factorRung - 1, 3) + (1UL << factorRung) & mask;
      } else
        bandFactor = _ReadNumber(ref bits, rung, 3) & mask;
    }

    // Factors start at two.
    var factor = bandFactor + 2 & mask;
    _ReadFactored(ref bits, rung, mask, factor, group);
    var used = 0UL;
    foreach (var number in group)
      used |= number;

    if (rung != 0 && factor > used)
      throw new InvalidDataException("A QB3 block is smaller than its factor.");

    bandRung = BitOperations.Log2((rung == 0 ? _Multiply(1, factor, mask) : used) | 1);
  }

  private static void _ReadFactored(ref _Bits bits, int rung, ulong mask, ulong factor, Span<ulong> group) {
    if (rung != 0)
      _ReadGroup(ref bits, rung, group, true);
    else {
      var ahead = bits.Peek();
      bits.Skip(_GROUP);
      for (var i = 0; i < _GROUP; ++i)
        group[i] = ahead >> i & 1;
    }

    foreach (ref var number in group)
      number = _Multiply(number, factor, mask);
  }

  /// <summary>Multiplies a number that has its sign in the lowest bit.</summary>
  private static ulong _Multiply(ulong number, ulong factor, ulong mask) => ((number >> 1) + (number & 1)) * (factor << 1) - (number & 1) & mask;

  private static byte[] _ToBytes(ulong[] samples, _Header header) {
    var size = header.SampleSize;
    var result = new byte[samples.Length * size];
    var factor = header.Factor;
    var shift = 64 - size * 8;
    var highest = _Highest(header);
    var mask = ulong.MaxValue >> shift;
    Span<byte> word = stackalloc byte[8];
    for (var i = 0; i < samples.Length; ++i) {
      var value = samples[i];
      if (factor > 1)
        value = header.IsSigned
          ? (ulong)(long)Int128.Clamp((Int128)((long)(value << shift) >> shift) * factor, -(Int128)highest - 1, highest) & mask
          : (ulong)UInt128.Min((UInt128)value * factor, highest);

      BinaryPrimitives.WriteUInt64LittleEndian(word, value);
      word[..size].CopyTo(result.AsSpan(i * size));
    }

    return result;
  }
}

using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Samsung NX sensor-strip decoding, before black correction, scaling or demosaicing.</summary>
/// <remarks>Converted from RawSpeed's Samsung V0, V1 and V2 decompressors (see the adjacent notice).</remarks>
internal static class SamsungDecompressor {

  private static InvalidDataException _Corrupt(string reason) => new($"Invalid Samsung SRW sensor data: {reason}.");

  internal static ushort[] Uncompressed(ReadOnlySpan<byte> strip, int width, int height, int depth, bool msb) {
    var packedPitch = (width * depth + 7) / 8;
    var words = strip.Length == width * height * 2;
    var pitch = words ? width * 2 : packedPitch;
    if (strip.Length != pitch * height)
      throw _Corrupt("uncompressed strip size does not match the dimensions and sample depth");

    var output = new ushort[width * height];
    for (var y = 0; y < height; ++y) {
      var row = strip.Slice(y * pitch, pitch);
      if (words) {
        for (var x = 0; x < width; ++x) {
          var word = row.Slice(x * 2, 2);
          output[y * width + x] = msb
            ? BinaryPrimitives.ReadUInt16BigEndian(word)
            : BinaryPrimitives.ReadUInt16LittleEndian(word);
          if (output[y * width + x] >= 1 << depth)
            throw _Corrupt("unpacked sample exceeds the stated depth");
        }
      } else {
        var reader = new Bits(row, msb ? BitOrder.Msb : BitOrder.Lsb);
        for (var x = 0; x < width; ++x)
          output[y * width + x] = (ushort)reader.Read(depth);
      }
    }

    return output;
  }

  internal static ushort[] V0(ReadOnlySpan<byte> strip, ReadOnlySpan<byte> offsets, int width, int height, int depth) {
    if (offsets.Length != height * 4)
      throw _Corrupt("invalid V0 row offset table length");

    var output = new ushort[width * height];
    Span<int> lengths = stackalloc int[4];
    Span<int> operations = stackalloc int[4];
    for (var y = 0; y < height; ++y) {
      var start = BinaryPrimitives.ReadUInt32LittleEndian(offsets[(y * 4)..]);
      var end = y + 1 == height ? (uint)strip.Length : BinaryPrimitives.ReadUInt32LittleEndian(offsets[((y + 1) * 4)..]);
      if (start >= end || end > strip.Length)
        throw _Corrupt("V0 row offsets are out of sequence or outside the strip");

      var bits = new Bits(strip.Slice((int)start, (int)(end - start)), BitOrder.Msb32);
      lengths.Fill(y < 2 ? 7 : 4);
      for (var x = 0; x < width; x += 16) {
        var vertical = bits.Read(1) != 0;
        for (var i = 0; i < 4; ++i)
          operations[i] = bits.Read(2);
        for (var i = 0; i < 4; ++i) {
          lengths[i] = operations[i] switch {
            1 => lengths[i] + 1,
            2 => lengths[i] - 1,
            3 => bits.Read(4),
            _ => lengths[i],
          };
          if (lengths[i] is < 0 or > 16)
            throw _Corrupt("V0 difference length is outside 0–16");
        }

        if (vertical && (y < 2 || x + 16 >= width))
          throw _Corrupt("V0 vertical predictor refers outside the supported block geometry");

        for (var parity = 0; parity < 2; ++parity) {
          var left = x == 0 ? 128 : output[y * width + x - 2 + parity];
          for (var i = parity; i < 16; i += 2) {
            var diff = bits.Signed(lengths[parity * 2 + (i >> 3)]);
            if (x + i >= width)
              continue;

            var prediction = vertical ? output[(y - 1 - parity) * width + x + i] : left;
            output[y * width + x + i] = _Sample(prediction + diff, depth);
          }
        }
      }
    }

    // The compressed layout exchanges the off-diagonal positions in the photosite cell.
    for (var y = 0; y + 1 < height; y += 2)
      for (var x = 0; x + 1 < width; x += 2) {
        var a = y * width + x + 1;
        var b = (y + 1) * width + x;
        (output[a], output[b]) = (output[b], output[a]);
      }

    return output;
  }

  internal static ushort[] V1(ReadOnlySpan<byte> strip, int width, int height) {
    var output = new ushort[width * height];
    var bits = new Bits(strip, BitOrder.Msb);
    Span<int> prediction = stackalloc int[2];
    for (var y = 0; y < height; ++y) {
      prediction[0] = y < 2 ? 0 : output[(y - 2) * width];
      prediction[1] = y < 2 ? 0 : output[(y - 2) * width + 1];
      for (var x = 0; x < width; ++x) {
        var length = _V1Length(ref bits);
        var diff = bits.Read(length);
        // JPEG magnitude coding: a leading zero denotes a negative value.
        if (length != 0 && diff < 1 << (length - 1))
          diff -= (1 << length) - 1;
        prediction[x & 1] += diff;
        output[y * width + x] = _Sample(prediction[x & 1], 12);
      }
    }

    return output;
  }

  private static int _V1Length(ref Bits bits) {
    // The complete prefix tree, in binary code order. Read only the bits
    // belonging to the symbol so the final sample needs no padded lookahead.
    switch (bits.Read(2)) {
      case 0: return bits.Read(1) == 0 ? 4 : 7; // 000, 001
      case 1: return 6; // 01
      case 2: return 5; // 10
    }

    switch (bits.Read(2)) {
      case 0: return 3; // 1100
      case 2: return 8; // 1110
      case 3: return 2; // 1111
    }

    if (bits.Read(1) != 0) return 1; // 11011
    if (bits.Read(1) == 0) return 0; // 110100
    if (bits.Read(1) == 0) return 9; // 1101010
    if (bits.Read(1) == 0) return 10; // 11010110
    if (bits.Read(1) == 0) return 11; // 110101110
    return bits.Read(1) == 0 ? 12 : 13; // 1101011110, 1101011111
  }

  internal static ushort[] V2(ReadOnlySpan<byte> strip, int width, int height, int depth) {
    var header = new Bits(strip, BitOrder.Msb32);
    header.Read(16); // version
    header.Read(4); // image format
    var storedDepth = header.Read(4) + 1;
    header.Read(8); // coding units and compression ratio
    var storedWidth = header.Read(16);
    var storedHeight = header.Read(16);
    header.Read(16); // tile width
    header.Read(4); // reserved
    var flags = header.Read(4);
    header.Read(8); // overlap
    header.Read(8); // reserved
    header.Read(8); // increment
    header.Read(2); // reserved
    var initial = header.Read(14);
    if (storedDepth != depth || storedWidth != width || storedHeight != height || flags > 7)
      throw _Corrupt("V2 header dimensions, bit depth or optimization flags are invalid");

    var output = new ushort[width * height];
    Span<int> history = stackalloc int[6];
    Span<int> baseline = stackalloc int[16];
    Span<int> lengths = stackalloc int[4];
    Span<int> operations = stackalloc int[4];
    var offset = 16;
    for (var y = 0; y < height; ++y) {
      if (offset >= strip.Length)
        throw _Corrupt("missing V2 row");

      var bits = new Bits(strip[offset..], BitOrder.Msb32);
      history.Fill(y < 2 ? 7 : 4);
      var scale = 0;
      var motion = 7;
      for (var x = 0; x < width; x += 16) {
        if ((flags & 4) == 0 && (x & 63) == 0)
          scale = bits.Read(2) switch { 0 => scale, 1 => scale - 2, 2 => scale + 2, _ => bits.Read(12) };

        if ((flags & 2) != 0)
          motion = bits.Read(1) != 0 ? 3 : 7;
        else if (bits.Read(1) == 0)
          motion = bits.Read(3);

        _V2Baseline(output, width, y, x, motion, initial, baseline);

        if ((flags & 1) == 0 && bits.Read(1) != 0)
          lengths.Clear();
        else {
          for (var i = 0; i < 4; ++i)
            operations[i] = bits.Read(2);
          for (var i = 0; i < 4; ++i) {
            var color = ((y & 1) != 0 ? i >> 1 : ((i >> 1) + 2) % 3) * 2;
            var length = operations[i] switch {
              0 => history[color],
              1 => history[color] + 1,
              2 => history[color] - 1,
              _ => bits.Read(4),
            };
            if (length < 0 || length > depth + 1)
              throw _Corrupt("invalid V2 difference length");
            history[color] = history[color + 1];
            history[color + 1] = lengths[i] = length;
          }
        }

        for (var i = 0; i < 16; ++i) {
          var diff = bits.Signed(lengths[i >> 2]);
          var position = ((i & 7) << 1) + (((y & 1) == 0) ? i >> 3 : 1 - (i >> 3));
          var value = baseline[position] + diff * (2 * scale + 1) + scale;
          output[y * width + x + position] = (ushort)Math.Clamp(value, 0, (1 << depth) - 1);
        }
      }

      // Each row starts on the next 16-byte boundary relative to the strip.
      offset += (bits.BytesConsumed + 15) & ~15;
    }

    return output;
  }

  private static void _V2Baseline(ushort[] output, int width, int y, int x, int motion, int initial, Span<int> baseline) {
    if (motion == 7) {
      for (var i = 0; i < 16; ++i)
        baseline[i] = x == 0 ? initial : output[y * width + x - 2 + (i & 1)];
      return;
    }

    if (y < 2)
      throw _Corrupt("V2 motion references a row before the start of the sensor");

    ReadOnlySpan<int> offsets = [-4, -2, -2, 0, 0, 2, 4];
    var average = motion is 2 or 4;
    for (var i = 0; i < 16; ++i) {
      var referenceX = x + i + offsets[motion];
      var redOrBlue = ((y + i) & 1) != 0;
      var referenceY = y - (redOrBlue ? 2 : 1);
      if (!redOrBlue)
        referenceX += (i & 1) == 0 ? 1 : -1;
      if (referenceX < 0 || referenceX >= width || (average && referenceX + 2 >= width))
        throw _Corrupt("V2 motion references a sample outside the sensor");

      var value = output[referenceY * width + referenceX];
      baseline[i] = average ? (value + output[referenceY * width + referenceX + 2] + 1) >> 1 : value;
    }
  }

  private static ushort _Sample(int value, int depth) {
    if (value < 0 || value >= 1 << depth)
      throw _Corrupt("sample exceeds the stated depth");

    return (ushort)value;
  }

  private enum BitOrder { Msb, Lsb, Msb32 }

  /// <summary>Bounded bit reader supporting Samsung's byte and little-endian word layouts.</summary>
  private ref struct Bits {
    private readonly ReadOnlySpan<byte> _data;
    private readonly BitOrder _order;
    private int _position;

    public Bits(ReadOnlySpan<byte> data, BitOrder order) {
      this._data = data;
      this._order = order;
    }

    public readonly int BytesConsumed => (_position + 7) / 8;

    public int Read(int count) {
      if (count < 0 || count > 16 || (long)this._position + count > (long)this._data.Length * 8)
        throw _Corrupt("truncated bitstream");

      var result = 0;
      var remaining = count;
      while (remaining > 0) {
        var byteIndex = this._position >> 3;
        var bitOffset = this._position & 7;
        var take = Math.Min(remaining, 8 - bitOffset);
        if (this._order == BitOrder.Msb32)
          byteIndex ^= 3;
        if (byteIndex >= this._data.Length)
          throw _Corrupt("truncated 32-bit bitstream word");

        var shift = this._order == BitOrder.Lsb ? bitOffset : 8 - bitOffset - take;
        var value = (this._data[byteIndex] >> shift) & ((1 << take) - 1);
        result = this._order == BitOrder.Lsb ? result | (value << (count - remaining)) : (result << take) | value;
        this._position += take;
        remaining -= take;
      }

      return result;
    }

    public int Signed(int count) {
      var value = this.Read(count);
      return count != 0 && (value & (1 << (count - 1))) != 0 ? value - (1 << count) : value;
    }
  }
}

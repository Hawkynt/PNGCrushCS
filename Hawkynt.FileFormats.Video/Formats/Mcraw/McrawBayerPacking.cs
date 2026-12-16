using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Mcraw;

/// <summary>Lossless packing of right-justified sensor samples, independent of the container.</summary>
internal static class McrawBayerPacking {

  // Each pair describes (sample group, number of low-to-high bits) in a byte column.
  // The byte columns are eight lanes wide. These are bitstream layout data, not SIMD code.
  private static readonly int[][] _Fields = [
    [],
    [1,1,1,1,1,1,1,1],
    [2,2,2,2,2,2,2,2],
    [3,3,2,3,3,2,3,3,1,1],
    [4,4,4,4,4,4,4,4],
    [5,3,5,3,5,3,5,2,1,5,2,1],
    [6,2,6,2,6,2,6,2,6,2,6,2],
  ];
  private static readonly int[][] _Groups = [
    [],
    [0,1,2,3,4,5,6,7],
    [0,1,2,3,4,5,6,7],
    [0,1,2,3,4,5,6,7,2,5],
    [0,1,2,3,4,5,6,7],
    [0,5,1,6,2,7,3,5,7,4,6,7],
    [0,6,1,6,2,6,3,7,4,7,5,7],
  ];

  internal static byte[] Decode(ReadOnlySpan<byte> data, int width, int height, int compression) {
    if (width <= 0 || height <= 0 || (long)width * height > int.MaxValue / 2)
      throw new InvalidDataException("Invalid MotionCam Bayer dimensions.");
    return compression switch {
      6 => _Legacy(data, width, height),
      7 => _Current(data, width, height),
      _ => throw new NotSupportedException($"MotionCam Bayer compression {compression} is not supported."),
    };
  }

  private static byte[] _Legacy(ReadOnlySpan<byte> data, int width, int height) {
    var paddedWidth = ((long)width + 31) / 32 * 32;
    var blocks = paddedWidth / 32 * height;
    if (blocks * 4 > data.Length)
      throw new InvalidDataException("Truncated legacy MotionCam Bayer frame.");
    var output = new byte[width * height * 2];
    Span<ushort> samples = stackalloc ushort[16];
    var position = 0;
    for (var y = 0; y < height; ++y)
      for (long x = 0; x < paddedWidth; x += 32)
        for (var parity = 0; parity < 2; ++parity) {
          var header = _Take(data, ref position, 2);
          var bits = header[0] >> 4;
          var reference = (header[0] & 15) * 256 + header[1];
          var depth = bits > 10 ? 16 : bits;
          var payload = _Take(data, ref position, depth * 2);
          uint accumulator = 0;
          var available = 0;
          var input = 0;
          for (var i = 0; i < samples.Length; ++i) {
            while (available < depth) {
              accumulator = (accumulator << 8) | payload[input++];
              available += 8;
            }
            available -= depth;
            samples[i] = unchecked((ushort)(reference + ((accumulator >> available) & ((1u << depth) - 1))));
            var column = x + i * 2 + parity;
            if (column < width)
              BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan((y * width + (int)column) * 2), samples[i]);
          }
        }
    return output;
  }

  private static byte[] _Current(ReadOnlySpan<byte> data, int width, int height) {
    if (data.Length < 16)
      throw new InvalidDataException("Truncated MotionCam Bayer header.");
    var encodedWidth = BinaryPrimitives.ReadUInt32LittleEndian(data);
    var encodedHeight = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    var bitsOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
    var refsOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
    if (encodedWidth < width || encodedHeight < height || encodedWidth % 64 != 0 || encodedHeight % 4 != 0
        || encodedWidth > (long)width + 63 || encodedHeight > (long)height + 3
        || bitsOffset < 16 || refsOffset <= bitsOffset || refsOffset > data.Length - 4)
      throw new InvalidDataException("Invalid MotionCam Bayer geometry or metadata offsets.");

    var planeCount = checked((int)((long)encodedWidth / 64 * encodedHeight));
    var paddedCount = checked((planeCount + 63) / 64 * 64);
    var bits = _Metadata(data.Slice((int)bitsOffset, (int)(refsOffset - bitsOffset)), paddedCount);
    var refs = _Metadata(data[(int)refsOffset..], paddedCount);
    var output = new byte[width * height * 2];
    Span<ushort> block = stackalloc ushort[64];
    var position = 16;
    var index = 0;
    var pixelData = data[..(int)bitsOffset];
    for (long y = 0; y < encodedHeight; y += 4)
      for (long x = 0; x < encodedWidth; x += 64)
        for (var phase = 0; phase < 4; ++phase) {
          _Unpack(pixelData, ref position, bits[index], block);
          var reference = refs[index++];
          for (var i = 0; i < 64; ++i) {
            var row = y + phase / 2 + (i / 32) * 2;
            var col = x + phase % 2 + (i % 32) * 2;
            if (row < height && col < width)
              BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(((int)row * width + (int)col) * 2),
                unchecked((ushort)(reference + block[i])));
          }
        }
    if (position != bitsOffset)
      throw new InvalidDataException("MotionCam Bayer payload does not end at its metadata offset.");
    return output;
  }

  private static ushort[] _Metadata(ReadOnlySpan<byte> data, int expectedCount) {
    if (data.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(data) != expectedCount
        || expectedCount / 64 * 2L > data.Length - 4)
      throw new InvalidDataException("Invalid MotionCam Bayer metadata count.");
    var result = new ushort[expectedCount];
    var position = 4;
    for (var at = 0; at < result.Length; at += 64) {
      var header = _Take(data, ref position, 2);
      var reference = (header[0] & 15) * 256 + header[1];
      var block = result.AsSpan(at, 64);
      _Unpack(data, ref position, header[0] >> 4, block);
      for (var i = 0; i < block.Length; ++i)
        block[i] = unchecked((ushort)(block[i] + reference));
    }
    return result;
  }

  private static int _Length(int code) => code switch {
    >= 0 and <= 6 => code * 8,
    7 or 8 => 64,
    9 or 10 => 80,
    >= 11 and <= 16 => 128,
    _ => throw new InvalidDataException($"Invalid MotionCam Bayer packing code {code}."),
  };

  private static void _Unpack(ReadOnlySpan<byte> data, ref int position, int code, Span<ushort> samples) {
    var payload = _Take(data, ref position, _Length(code));
    samples.Clear();
    switch (code) {
      case 0:
        return;
      case <= 6: {
        var groups = _Groups[code];
        var fields = _Fields[code];
        Span<int> shifts = stackalloc int[8];
        shifts.Clear();
        var column = 0;
        var bit = 0;
        for (var field = 0; field < fields.Length; ++field) {
          var group = groups[field];
          var depth = fields[field];
          var mask = (1 << depth) - 1;
          for (var lane = 0; lane < 8; ++lane)
            samples[group * 8 + lane] |= (ushort)(((payload[column * 8 + lane] >> bit) & mask) << shifts[group]);
          shifts[group] += depth;
          bit += depth;
          if (bit == 8) {
            bit = 0;
            ++column;
          }
        }
        return;
      }
      case 7 or 8:
        for (var i = 0; i < 64; ++i)
          samples[i] = payload[i];
        return;
      case 9 or 10:
        for (var group = 0; group < 8; ++group)
          for (var lane = 0; lane < 8; ++lane) {
            var start = group / 4 * 40;
            var low = payload[start + group % 4 * 8 + lane];
            var high = (payload[start + 32 + lane] >> (group % 4 * 2)) & 3;
            samples[group * 8 + lane] = (ushort)(low | high << 8);
          }
        return;
      default:
        for (var i = 0; i < 64; ++i)
          samples[i] = BinaryPrimitives.ReadUInt16LittleEndian(payload[(i * 2)..]);
        return;
    }
  }

  // Type 6 packs two alternating 16-site groups per 32-site row block.
  internal static byte[] EncodeLegacy(ReadOnlySpan<byte> pixels, int width, int height) {
    using var output = new MemoryStream();
    using var writer = new BinaryWriter(output);
    Span<ushort> block = stackalloc ushort[16];
    for (var y = 0; y < height; ++y)
      for (long x = 0; x < width; x += 32)
        for (var parity = 0; parity < 2; ++parity) {
          for (var i = 0; i < block.Length; ++i) {
            var col = (int)Math.Min(x + i * 2 + parity, width - 1L);
            block[i] = BinaryPrimitives.ReadUInt16LittleEndian(pixels[((y * width + col) * 2)..]);
          }
          var reference = Math.Min(_Minimum(block), (ushort)4095);
          var maximum = 0;
          foreach (var sample in block)
            maximum = Math.Max(maximum, sample - reference);
          var bits = maximum == 0 ? 0 : System.Numerics.BitOperations.Log2((uint)maximum) + 1;
          var code = bits > 10 ? 15 : bits;
          var depth = bits > 10 ? 16 : bits;
          writer.Write((byte)((code << 4) | (reference >> 8)));
          writer.Write((byte)reference);
          uint accumulator = 0;
          var available = 0;
          foreach (var sample in block) {
            accumulator = (accumulator << depth) | (uint)(sample - reference);
            available += depth;
            while (available >= 8) {
              available -= 8;
              writer.Write((byte)(accumulator >> available));
            }
          }
        }
    // The reference reader reserves the final byte for its optional offset markers.
    writer.Write((byte)0);
    return output.ToArray();
  }

  /// <summary>Writes current-mode tiles, with independently coded bit-width and reference tables.</summary>
  internal static byte[] Encode(ReadOnlySpan<byte> pixels, int width, int height) {
    var encodedWidth = checked((width + 63) / 64 * 64);
    var encodedHeight = checked((height + 3) / 4 * 4);
    var count = checked(encodedWidth / 64 * encodedHeight);
    var paddedCount = checked((count + 63) / 64 * 64);
    var codes = new ushort[paddedCount];
    var refs = new ushort[paddedCount];
    using var output = new MemoryStream();
    using var writer = new BinaryWriter(output);
    writer.Write(encodedWidth);
    writer.Write(encodedHeight);
    writer.Write(0);
    writer.Write(0);
    Span<ushort> block = stackalloc ushort[64];
    var index = 0;
    for (var y = 0; y < encodedHeight; y += 4)
      for (var x = 0; x < encodedWidth; x += 64)
        for (var phase = 0; phase < 4; ++phase) {
          for (var i = 0; i < 64; ++i) {
            var row = Math.Min(y + phase / 2 + i / 32 * 2, height - 1);
            var col = Math.Min(x + phase % 2 + i % 32 * 2, width - 1);
            block[i] = BinaryPrimitives.ReadUInt16LittleEndian(pixels[((row * width + col) * 2)..]);
          }
          var reference = _Minimum(block);
          refs[index] = reference;
          codes[index++] = (ushort)_Pack(writer, block, reference, false);
        }

    var bitsOffset = checked((uint)output.Position);
    _WriteMetadata(writer, codes);
    var refsOffset = checked((uint)output.Position);
    _WriteMetadata(writer, refs);
    output.Position = 8;
    writer.Write(bitsOffset);
    writer.Write(refsOffset);
    return output.ToArray();
  }

  private static void _WriteMetadata(BinaryWriter writer, ushort[] values) {
    writer.Write(values.Length);
    Span<ushort> block = stackalloc ushort[64];
    for (var at = 0; at < values.Length; at += 64) {
      values.AsSpan(at, 64).CopyTo(block);
      _Pack(writer, block, Math.Min(_Minimum(block), (ushort)4095), true);
    }
  }

  private static ushort _Minimum(ReadOnlySpan<ushort> values) {
    var minimum = ushort.MaxValue;
    foreach (var value in values)
      minimum = Math.Min(minimum, value);
    return minimum;
  }

  private static int _Pack(BinaryWriter writer, Span<ushort> samples, ushort reference, bool header) {
    var maximum = 0;
    for (var i = 0; i < samples.Length; ++i) {
      samples[i] -= reference;
      maximum = Math.Max(maximum, samples[i]);
    }
    var bits = System.Numerics.BitOperations.Log2((uint)maximum | 1) + 1;
    var code = maximum == 0 ? 0 : bits <= 6 ? bits : bits <= 8 ? 8 : bits <= 10 ? 10 : 15;
    if (header) {
      writer.Write((byte)((code << 4) | (reference >> 8)));
      writer.Write((byte)reference);
    }
    Span<byte> payload = stackalloc byte[128];
    payload = payload[.._Length(code)];
    payload.Clear();
    if (code is >= 1 and <= 6) {
      var fields = _Fields[code];
      var groups = _Groups[code];
      Span<int> shifts = stackalloc int[8];
      shifts.Clear();
      var column = 0;
      var bit = 0;
      for (var field = 0; field < fields.Length; ++field) {
        var group = groups[field];
        var depth = fields[field];
        var mask = (1 << depth) - 1;
        for (var lane = 0; lane < 8; ++lane)
          payload[column * 8 + lane] |= (byte)(((samples[group * 8 + lane] >> shifts[group]) & mask) << bit);
        shifts[group] += depth;
        bit += depth;
        if (bit == 8) {
          bit = 0;
          ++column;
        }
      }
    } else if (code == 8) {
      for (var i = 0; i < 64; ++i)
        payload[i] = (byte)samples[i];
    } else if (code == 10) {
      for (var group = 0; group < 8; ++group)
        for (var lane = 0; lane < 8; ++lane) {
          var value = samples[group * 8 + lane];
          var start = group / 4 * 40;
          payload[start + group % 4 * 8 + lane] = (byte)value;
          payload[start + 32 + lane] |= (byte)((value >> 8) << (group % 4 * 2));
        }
    } else if (code == 15) {
      for (var i = 0; i < 64; ++i)
        BinaryPrimitives.WriteUInt16LittleEndian(payload[(i * 2)..], samples[i]);
    }
    writer.Write(payload);
    return code;
  }

  private static ReadOnlySpan<byte> _Take(ReadOnlySpan<byte> data, ref int position, int length) {
    if (position < 0 || length < 0 || position > data.Length - length)
      throw new InvalidDataException("Truncated MotionCam Bayer block.");
    var result = data.Slice(position, length);
    position += length;
    return result;
  }
}

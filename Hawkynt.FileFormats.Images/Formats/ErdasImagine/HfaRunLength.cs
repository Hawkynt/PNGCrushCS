using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.ErdasImagine;

/// <summary>The ESRI run-length block compression HFA files use (<c>compressionType</c> 1, "RLC compression").</summary>
/// <remarks>
/// Converted from <c>UncompressBlock</c> in GDAL's <c>frmts/hfa/hfaband.cpp</c> and <c>HFACompress</c>
/// in <c>hfacompress.cpp</c> (MIT, see <c>THIRD-PARTY-NOTICE.GDAL.txt</c>). A block is a 13-byte header —
/// the minimum value (uint32), the run count (int32, -1 for a block that is only bit-reduced), the
/// offset of the value stream (int32) and the bits per value (byte) — then run lengths of one to four
/// bytes whose top two bits give their own length, then the values, offset by the minimum, MSB first.
/// Floating-point samples are carried as the 32-bit integers with their bit pattern, as GDAL does.
/// </remarks>
internal static class HfaRunLength {

  private const int _HEADER = 13;

  /// <summary>Whether a type can be run-length coded at all; the 64- and 128-bit types cannot.</summary>
  public static bool Supports(ErdasImagineDataType type) => HfaSamples.BitsOf(type) <= 32;

  /// <summary>Expands one compressed block into <paramref name="pixels"/> unpacked samples.</summary>
  public static void Decode(ReadOnlySpan<byte> block, Span<byte> elements, int pixels, ErdasImagineDataType type) {
    if (!Supports(type))
      throw new InvalidDataException($"A run-length compressed block of {HfaSamples.NameOf(type)} samples is not something the format defines.");

    _Need(block, _HEADER);
    var minimum = BinaryPrimitives.ReadUInt32LittleEndian(block);
    var runs = BinaryPrimitives.ReadInt32LittleEndian(block[4..]);
    var valuesAt = BinaryPrimitives.ReadInt32LittleEndian(block[8..]);
    int bits = block[12];
    if (bits is not (0 or 1 or 2 or 4 or 8 or 16 or 32))
      throw new InvalidDataException($"A compressed block stores its values in {bits} bits, which the format does not use.");

    // Not run-length coded at all, only reduced in precision.
    if (runs == -1) {
      _Need(block, _HEADER + (int)(((long)bits * pixels + 7) / 8));
      var bit = 0L;
      var reader = block[_HEADER..];
      for (var i = 0; i < pixels; ++i)
        _Store(elements, type, i, unchecked((int)(_Value(reader, bits, ref bit) + minimum)));

      return;
    }

    if (runs < 0 || valuesAt < 0)
      throw new InvalidDataException($"A compressed block claims {runs} runs with values at {valuesAt}.");

    _Need(block, (int)Math.Min(int.MaxValue, valuesAt + ((long)bits * runs + 7) / 8));
    var counter = _HEADER;
    var valueBit = 0L;
    var values = block[valuesAt..];
    var output = 0;
    for (var run = 0; run < runs; ++run) {
      _Need(block, counter + 1);
      var lead = block[counter];
      var length = (lead >> 6) + 1;
      _Need(block, counter + length);
      var repeat = (long)(lead & 0x3F);
      for (var i = 1; i < length; ++i)
        repeat = repeat * 256 + block[counter + i];

      counter += length;
      var value = unchecked((int)(_Value(values, bits, ref valueBit) + minimum));

      // GDAL clips a run that would overflow the block rather than refusing it.
      if (repeat > pixels - output)
        repeat = pixels - output;

      for (var i = 0; i < repeat; ++i)
        _Store(elements, type, output++, value);
    }
  }

  private static void _Need(ReadOnlySpan<byte> block, int bytes) {
    if (bytes < 0 || block.Length < bytes)
      throw new InvalidDataException($"A compressed block needs {bytes} bytes and holds {block.Length}.");
  }

  private static uint _Value(ReadOnlySpan<byte> values, int bits, ref long bit) {
    uint value;
    switch (bits) {
      case 0:
        return 0;
      case 1:
      case 2:
      case 4:
        value = (uint)(values[(int)(bit >> 3)] >> (int)(bit & 7)) & ((1u << bits) - 1);
        bit += bits;
        return value;
      case 8:
        value = values[(int)(bit >> 3)];
        break;
      case 16:
        value = BinaryPrimitives.ReadUInt16BigEndian(values[(int)(bit >> 3)..]);
        break;
      default:
        value = BinaryPrimitives.ReadUInt32BigEndian(values[(int)(bit >> 3)..]);
        break;
    }

    bit += bits;
    return value;
  }

  private static void _Store(Span<byte> elements, ErdasImagineDataType type, int index, int value) {
    switch (type) {
      case ErdasImagineDataType.U1: elements[index] = (byte)(value == 1 ? 1 : 0); break;
      case ErdasImagineDataType.U2: elements[index] = (byte)(value & 3); break;
      case ErdasImagineDataType.U4: elements[index] = (byte)(value & 15); break;
      case ErdasImagineDataType.U8:
      case ErdasImagineDataType.S8: elements[index] = (byte)value; break;
      case ErdasImagineDataType.U16:
      case ErdasImagineDataType.S16: BinaryPrimitives.WriteUInt16LittleEndian(elements[(index * 2)..], (ushort)value); break;
      default: BinaryPrimitives.WriteInt32LittleEndian(elements[(index * 4)..], value); break;
    }
  }

  /// <summary>Compresses one block of unpacked samples, or returns null where that would not make it smaller.</summary>
  /// <remarks><c>HFACompress::compressBlock</c>: values are stored in 8, 16 or 32 bits, whichever holds the range.</remarks>
  public static byte[]? Encode(ReadOnlySpan<byte> elements, int pixels, ErdasImagineDataType type) {
    if (!Supports(type) || pixels == 0)
      return null;

    var rawSize = (int)(((long)pixels * HfaSamples.BitsOf(type) + 7) / 8);
    var minimum = uint.MaxValue;
    var maximum = 0u;
    for (var i = 0; i < pixels; ++i) {
      var v = _Raw(elements, type, i);
      minimum = Math.Min(minimum, v);
      maximum = Math.Max(maximum, v);
    }

    var range = maximum - minimum;
    var bits = range < 0xFF ? 8 : range < 0xFFFF ? 16 : 32;
    var counts = new byte[pixels * 4 + 4];
    var values = new byte[pixels * 4 + 4];
    var countSize = 0;
    var valueSize = 0;
    var runs = 0;

    void Emit(uint value, uint repeat) {
      if (repeat < 0x40) {
        counts[countSize++] = (byte)repeat;
      } else if (repeat < 0x4000) {
        counts[countSize++] = (byte)((repeat >> 8) | 0x40);
        counts[countSize++] = (byte)repeat;
      } else if (repeat < 0x400000) {
        counts[countSize++] = (byte)((repeat >> 16) | 0x80);
        counts[countSize++] = (byte)(repeat >> 8);
        counts[countSize++] = (byte)repeat;
      } else {
        counts[countSize++] = (byte)((repeat >> 24) | 0xC0);
        counts[countSize++] = (byte)(repeat >> 16);
        counts[countSize++] = (byte)(repeat >> 8);
        counts[countSize++] = (byte)repeat;
      }

      var stored = value - minimum;
      switch (bits) {
        case 8: values[valueSize++] = (byte)stored; break;
        case 16: BinaryPrimitives.WriteUInt16BigEndian(values.AsSpan(valueSize), (ushort)stored); valueSize += 2; break;
        default: BinaryPrimitives.WriteUInt32BigEndian(values.AsSpan(valueSize), stored); valueSize += 4; break;
      }

      ++runs;
    }

    var last = _Raw(elements, type, 0);
    var start = 0;
    for (var i = 1; i < pixels; ++i) {
      var v = _Raw(elements, type, i);
      if (v == last)
        continue;

      Emit(last, (uint)(i - start));
      if (valueSize > rawSize)
        return null;

      last = v;
      start = i;
    }

    Emit(last, (uint)(pixels - start));
    if (countSize + valueSize + _HEADER >= rawSize)
      return null;

    var block = new byte[_HEADER + countSize + valueSize];
    BinaryPrimitives.WriteUInt32LittleEndian(block, minimum);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(4), runs);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(8), _HEADER + countSize);
    block[12] = (byte)bits;
    counts.AsSpan(0, countSize).CopyTo(block.AsSpan(_HEADER));
    values.AsSpan(0, valueSize).CopyTo(block.AsSpan(_HEADER + countSize));
    return block;
  }

  /// <summary>One sample as the unsigned 32-bit pattern the coder compares (<c>valueAsUInt32</c>).</summary>
  private static uint _Raw(ReadOnlySpan<byte> elements, ErdasImagineDataType type, int index) => HfaSamples.BitsOf(type) switch {
    <= 8 => elements[index],
    16 => BinaryPrimitives.ReadUInt16LittleEndian(elements[(index * 2)..]),
    _ => BinaryPrimitives.ReadUInt32LittleEndian(elements[(index * 4)..]),
  };
}

using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Hnm;

/// <summary>Interleaved word-bit and byte operands used by early Cryo raster streams.</summary>
internal ref struct HnmRasterInput(ReadOnlySpan<byte> data) {

  private ReadOnlySpan<byte> _remaining = data;
  private ushort _bits;
  private int _bitsLeft;

  public readonly int Remaining => this._remaining.Length;

  public ReadOnlySpan<byte> Take(int size) {
    if ((uint)size > (uint)this._remaining.Length)
      throw new InvalidDataException("A Cryo HNM raster operand is truncated.");
    var result = this._remaining[..size];
    this._remaining = this._remaining[size..];
    return result;
  }

  public byte Byte() => this.Take(1)[0];

  public ushort Word() => BinaryPrimitives.ReadUInt16LittleEndian(this.Take(2));

  public bool Bit(bool highFirst = false) {
    if (this._bitsLeft == 0) {
      this._bits = this.Word();
      this._bitsLeft = 16;
    }
    var index = highFirst ? --this._bitsLeft : 16 - this._bitsLeft--;
    return (this._bits & (1 << index)) != 0;
  }

  public int Nibble(ref int savedLow) {
    if (savedLow >= 0) {
      var result = savedLow;
      savedLow = -1;
      return result;
    }
    var value = this.Byte();
    savedLow = value & 15;
    return value >> 4;
  }
}

/// <summary>Bounded HNM raster expansion from the documented HSQ and split-raster wire grammar.</summary>
internal static class HnmRaster {

  internal static int ExpandLz(ref HnmRasterInput input, Span<byte> output, bool wrapSegment) {
    var written = 0;
    while (true) {
      if (input.Bit()) {
        if (written == output.Length)
          throw new InvalidDataException("HNM LZ literal exceeds the output buffer.");
        output[written++] = input.Byte();
        continue;
      }

      int distance, length;
      if (!input.Bit()) {
        length = 2 + (input.Bit() ? 2 : 0) + (input.Bit() ? 1 : 0);
        distance = 256 - input.Byte();
      } else {
        var descriptor = input.Word();
        distance = 8192 - (descriptor >> 3);
        length = descriptor & 7;
        if (length == 0) {
          length = input.Byte();
          if (length == 0)
            return written;
        }
        length += 2;
      }

      if (length > output.Length - written || (!wrapSegment && distance > written))
        throw new InvalidDataException("HNM LZ backreference exceeds the raster.");
      for (var i = 0; i < length; ++i) {
        var source = wrapSegment ? (written - distance) & 0xFFFF : written - distance;
        output[written++] = output[source];
      }
    }
  }

  internal static byte[] ExpandHnm1(ReadOnlySpan<byte> data) {
    if (data.Length < 6)
      throw new InvalidDataException("HNM1 compressed raster header is truncated.");
    var checksum = 0;
    foreach (var b in data[..6])
      checksum += b;
    return (checksum & 255) switch {
      171 => _Hsq(data),
      173 => _SplitRaster(data),
      var unknown => throw new NotSupportedException($"HNM1 raster checksum {unknown} is undocumented or unsupported."),
    };
  }

  private static byte[] _Hsq(ReadOnlySpan<byte> data) {
    var length = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var packedLength = BinaryPrimitives.ReadUInt16LittleEndian(data[3..]);
    if (data[2] != 0 || packedLength != data.Length)
      throw new InvalidDataException("HNM1 HSQ header disagrees with the packet length.");
    var output = new byte[length];
    var input = new HnmRasterInput(data[6..]);
    if (ExpandLz(ref input, output, false) != output.Length || input.Remaining != 0)
      throw new InvalidDataException("HNM1 HSQ terminator disagrees with the declared raster length.");
    return output;
  }

  private static byte[] _SplitRaster(ReadOnlySpan<byte> data) {
    var rasterLength = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var count = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    var flags = data[4];
    if ((flags & ~0xC4) != 0)
      throw new NotSupportedException($"HNM1 split-raster flags 0x{flags:X2} are unsupported.");
    if (count > rasterLength)
      throw new InvalidDataException("HNM1 split-raster sample count exceeds its raster length.");

    var input = new HnmRasterInput(data[6..]);
    var coordinateLength = (flags & 4) == 0 ? 4 : 0;
    var output = new byte[coordinateLength + rasterLength];
    input.Take(coordinateLength).CopyTo(output);
    var samples = new byte[count];
    var low = -1;
    for (var at = 0; at < count;) {
      var tag = input.Byte();
      if (tag < 128) {
        samples[at++] = tag == 0 ? (byte)0 : (byte)(tag | ((flags & 64) << 1));
      } else {
        var nibble = input.Nibble(ref low);
        var distance = 1 + ((tag & 127) << 1) + (nibble & 1);
        var length = 2 + (nibble >> 1);
        if (distance > at || length > count - at)
          throw new InvalidDataException("HNM1 split-raster sample reference exceeds the sample table.");
        for (var i = 0; i < length; ++i) {
          samples[at] = samples[at - distance];
          ++at;
        }
      }
    }

    low = -1;
    var cursor = coordinateLength;
    foreach (var sample in samples) {
      var run = _ReadSplitRun(ref input, (flags & 128) != 0, ref low);
      if (run > output.Length - cursor)
        throw new InvalidDataException("HNM1 split-raster run exceeds the raster.");
      output.AsSpan(cursor, run).Fill(sample);
      cursor += run;
    }
    if (cursor != output.Length || input.Remaining is not (0 or 2))
      throw new InvalidDataException("HNM1 split-raster output disagrees with its declared length.");
    return output;
  }

  private static int _ReadSplitRun(ref HnmRasterInput input, bool longFirst, ref int low) {
    if (!input.Bit(true))
      return 1;
    if (!input.Bit(true))
      return longFirst ? _Extended(ref input, ref low) : 2;
    if (!input.Bit(true))
      return longFirst ? 2 : 3;
    if (!input.Bit(true))
      return longFirst ? 3 : 4;
    return longFirst ? 4 : _Extended(ref input, ref low);
  }

  private static int _Extended(ref HnmRasterInput input, ref int low) {
    var nibble = input.Nibble(ref low);
    return nibble == 0 ? 20 + input.Byte() : 4 + nibble;
  }

  internal static byte[] ExpandRows(ReadOnlySpan<byte> data, int width, int height, bool reverseCommands, bool requireEnd = false) {
    var output = new byte[checked(width * height)];
    var input = new HnmRasterInput(data);
    for (var row = 0; row < height; ++row) {
      var destination = output.AsSpan(row * width, width);
      while (!destination.IsEmpty) {
        var op = input.Byte();
        var literal = reverseCommands ? op != 0 : op < 128;
        var count = literal ? op + 1 : 257 - op;
        if (count > destination.Length)
          throw new InvalidDataException("HNM RLE command crosses a row boundary.");
        if (literal)
          input.Take(count).CopyTo(destination);
        else
          destination[..count].Fill(input.Byte());
        destination = destination[count..];
      }
    }
    if (requireEnd && input.Remaining != 0)
      throw new InvalidDataException("HNM RLE raster has trailing bytes.");
    return output;
  }
}

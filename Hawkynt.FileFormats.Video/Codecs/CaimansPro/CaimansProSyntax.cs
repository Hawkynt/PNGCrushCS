using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

internal sealed class CaimansProSyntax(ReadOnlyMemory<byte> data) {

  internal const string Id = "caimanspro";
  internal const int ResidentSize = 0x7050;
  internal const int BufferSize = 0xae00;

  /// <summary>The largest cartridge the codec configuration may carry: the GBA ROM address space.</summary>
  internal const int MaxRomSize = 32 * 1024 * 1024;
  private static readonly (int Width, int Height)[] _SIZES =
    [(160, 120), (128, 96), (176, 144), (352, 288), (704, 576), (240, 180), (320, 240)];

  internal static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec == CodecTag.None && stream.CodecId == Id;

  internal static void Validate(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.CodecPrivateData.Length <= ResidentSize)
      throw new NotSupportedException("Caimans Pro requires its explicit codec identity and caller-supplied resident ROM tables.");
    if (stream.CodecPrivateData.Length > ResidentSize + MaxRomSize)
      throw new NotSupportedException("Caimans Pro codec configuration exceeds the 32 MiB cartridge address space.");
    if (!ValidSize(stream.Width, stream.Height))
      throw new NotSupportedException("Caimans Pro requires a picture within the 240x160 GBA display and padded plane capacities.");
  }

  internal static bool ValidSize(int width, int height)
    => width is > 0 and <= 240 && height is > 0 and <= 160
      && Align(width) * Align(height) <= 0x9600
      && Align((width + 3) / 4) * Align((height + 3) / 4) <= 0xc00;

  internal static int Align(int value) => (value + 15) & ~15;

  internal static (int Offset, int Width, int Height) Plane(int plane, int width, int height)
    => plane == 0 ? (0, width, height)
      : (plane == 1 ? 0x9600 : 0xa200, (width + 3) / 4, (height + 3) / 4);

  internal static byte[] DescramblePrefix(ReadOnlySpan<byte> packet) {
    Require(packet.Length >= 36, "obfuscated picture header");
    // Only the first four words after the start code are changed. A lengthless
    // chunk may hold many pictures, so copying the whole remainder is wasteful.
    var copy = packet[..20].ToArray();
    for (var i = 0; i < 4; ++i) {
      var word = BinaryPrimitives.ReadUInt32LittleEndian(copy.AsSpan(4 + 4 * i));
      var other = BinaryPrimitives.ReadUInt32LittleEndian(packet[(4 + 4 * (7 - i))..]);
      BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(4 + 4 * i), ((word >> 16) | (word << 16)) ^ other);
    }
    return copy;
  }

  internal static (bool Intra, int Width, int Height) ReadHeader(ref Bits bits, int width, int height) {
    var start = bits.Read(22);
    Require((start & ~0x70u) == 0 && (start & 0x60) != 0, "picture start code");
    bits.Skip(8);
    var type = bits.Read(2);
    Require(type <= 1, "picture type");
    if (type == 0) {
      if (start is 0x50 or 0x60)
        bits.Skip(16);
      if ((start ^ 0x10) > 0x4f)
        bits.Skip(8 * (int)bits.Read(8));
      bits.Skip(5);
      var format = (int)bits.Read(3);
      if (format == 7) {
        width = (int)bits.Read(12);
        height = (int)bits.Read(12);
      } else
        (width, height) = _SIZES[format];
    }
    Require(ValidSize(width, height), "picture geometry or missing intra reference");
    if (bits.Read(1) != 0) {
      bits.Skip(2);
      if (bits.Read(2) != 0)
        throw new NotSupportedException("Caimans Pro picture header uses unrecovered optional flags.");
    }
    if (bits.Read(1) != 0) {
      bits.Skip(6);
      var length = 2;
      do {
        bits.Skip(length);
        length = 8;
      } while (bits.Read(1) != 0);
    }
    return (type == 0, width, height);
  }

  private ReadOnlySpan<byte> _Resident(int offset, int length) {
    Require(offset >= 0 && length >= 0 && offset <= ResidentSize - length, "resident table bounds");
    return data.Span.Slice(offset, length);
  }

  internal int U8(int offset) => this._Resident(offset, 1)[0];
  internal int S8(int offset) => unchecked((sbyte)this.U8(offset));
  internal int S16(int offset) => BinaryPrimitives.ReadInt16LittleEndian(this._Resident(offset, 2));

  internal ReadOnlySpan<byte> Book(bool intra, int level, int area) {
    Require(level is >= 0 and <= 3, "codebook level");
    var pointer = BinaryPrimitives.ReadUInt32LittleEndian(this._Resident((intra ? 0x1d20 : 0x2640) + level * 4, 4));
    var size = 96 * area;
    if (pointer >= 0x03000000 && pointer - 0x03000000 <= ResidentSize - size)
      return this._Resident((int)(pointer - 0x03000000), size);
    if (pointer >= 0x08000000 && pointer - 0x08000000 <= data.Length - ResidentSize - size)
      return data.Span.Slice(ResidentSize + (int)(pointer - 0x08000000), size);
    throw new InvalidDataException("Invalid Caimans Pro codebook pointer.");
  }

  internal (int Value, int Length) Mode(bool intra, int level, int index) {
    var stride = intra ? 128 : 64;
    return (this.S8((intra ? 0x15c0 : 0x1a40) + level * stride + index),
      this.U8((intra ? 0x12c0 : 0x18c0) + level * stride + index));
  }

  internal int ReadMode(ref Bits bits, bool intra, int level) {
    var peek = intra ? 7 : 6;
    var (value, length) = this.Mode(intra, level, (int)bits.Peek(peek));
    Require(value is >= -1 and <= 6 && length > 0 && length <= peek, "leaf mode VLC");
    bits.Skip(length);
    return value;
  }

  internal (int Value, int Length) Value(bool intra, uint look) {
    int index;
    if (intra) {
      if (look >= 0x25000000) {
        index = (int)(look >> 24) - 0x25;
        return (this.U8(0x11e0 + index), this.U8(0x1100 + index));
      }
      if (look >= 0x03400000) {
        index = (int)(look >> 22);
        return (this.U8(0x1060 + index - 0x0d), index < 0x2c ? 10 : 9);
      }
      if (look >= 0x00040000) {
        index = (int)(look >> 18) - 1;
        return (this.U8(0x0f80 + index), this.U8(0x0ea0 + index));
      }
      index = (int)(look >> 12);
      return (this.U8(0x0e60 + index), this.U8(0x0e20 + index));
    }

    if (look >= 0x0b000000) {
      index = (int)(look >> 24) - 0x0b;
      return (this.S8(0x0d20 + index), this.U8(0x0c20 + index));
    }
    if (look >= 0x01200000) {
      index = (int)(look >> 20) - 0x12;
      return (this.S8(0x0b80 + index), this.U8(0x0ae0 + index));
    }
    if (look >= 0x002e0000) {
      index = (int)(look >> 17) - 0x17;
      return (this.S8(0x0a60 + index), this.U8(0x09e0 + index));
    }
    if (look >= 0x00094000) {
      index = (int)(look >> 14) - 0x25;
      return (this.S8(0x0940 + index), this.U8(0x08a0 + index));
    }
    if (look >= 0x00049000) {
      index = (int)(look >> 12);
      return (this.S16(0x0800 + index * 2 - 0x92), index < 0x5a ? 20 : 19);
    }
    index = (int)(look >> 10);
    return (this.S16(0x05a0 + index * 2), index < 0x106 ? 22 : 21);
  }

  internal int ReadValue(ref Bits bits, bool intra) {
    var (value, length) = this.Value(intra, bits.Peek(32));
    Require(value >= -256 && length is >= 1 and <= 24, "leaf value VLC");
    bits.Skip(length);
    return value;
  }

  internal (int Type, int Length) Macroblock(int index)
    => (this.S16(0x1d00 + index * 4), this.U8(0x1d02 + index * 4));

  internal int ReadMacroblock(ref Bits bits) {
    var (type, length) = this.Macroblock((int)bits.Peek(3));
    Require(type is >= 0 and <= 3 && length is >= 1 and <= 3, "macroblock VLC");
    bits.Skip(length);
    return type;
  }

  internal int ReadMotion(ref Bits bits) {
    var look = bits.Peek(32);
    if ((look & 0x80000000) != 0) {
      bits.Skip(1);
      return 0;
    }
    var shortCode = look >= 0x06000000;
    var index = shortCode ? (int)(look >> 25) - 3 : (int)(look >> 20) - 2;
    Require(index >= 0, "motion VLC index");
    var magnitude = this.S8((shortCode ? 0x1cc0 : 0x1c20) + index);
    var length = this.S8((shortCode ? 0x1c80 : 0x1bc0) + index);
    Require(magnitude >= 0 && length is >= 1 and <= 20, "motion VLC");
    var negative = (look & (0x80000000u >> (length - 1))) != 0;
    bits.Skip(length);
    return negative ? -magnitude : magnitude;
  }

  internal static void Require(bool condition, string field) {
    if (!condition)
      throw new InvalidDataException($"Invalid Caimans Pro {field}.");
  }

  internal ref struct Bits {
    private readonly ReadOnlySpan<byte> _bytes;
    private readonly ReadOnlySpan<byte> _prefix;
    private int _position;

    internal Bits(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> prefix = default) {
      this._bytes = bytes;
      this._prefix = prefix;
    }
    internal readonly int Position => this._position;

    internal readonly uint Peek(int count) {
      uint value = 0;
      for (var i = 0; i < count; ++i) {
        var bit = (long)this._position + i;
        value <<= 1;
        if (bit < (long)this._bytes.Length * 8) {
          var index = (int)(bit >> 3);
          var sample = index < this._prefix.Length ? this._prefix[index] : this._bytes[index];
          value |= (uint)((sample >> (7 - ((int)bit & 7))) & 1);
        }
      }
      return value;
    }

    internal uint Read(int count) {
      var value = this.Peek(count);
      this.Skip(count);
      return value;
    }

    internal void Skip(int count) {
      Require(count >= 0 && (long)this._position + count <= (long)this._bytes.Length * 8
        && this._position <= int.MaxValue - count, "truncated bitstream");
      this._position += count;
    }
  }

  internal sealed class BitWriter {
    private readonly List<byte> _bytes = [];
    private int _position;

    internal void Put(uint value, int count) {
      for (var bit = count - 1; bit >= 0; --bit) {
        if ((this._position & 7) == 0)
          this._bytes.Add(0);
        this._bytes[^1] |= (byte)(((value >> bit) & 1) << (7 - (this._position++ & 7)));
      }
    }

    internal byte[] Finish() {
      var length = 4 * ((this._position + 55) / 32);
      while (this._bytes.Count < length)
        this._bytes.Add(0);
      return this._bytes.ToArray();
    }
  }
}

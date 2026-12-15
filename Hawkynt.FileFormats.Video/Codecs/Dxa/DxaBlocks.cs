using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Dxa;

/// <summary>4x4 predicted blocks in DXA methods 12 and 13.</summary>
internal static class DxaBlocks {

  // Half-block mask expansions, defined by the DXA method 12 wire format.
  private static ReadOnlySpan<byte> _HighShifts => [0, 8, 8, 8, 4, 4];
  private static ReadOnlySpan<byte> _LowShifts => [0, 0, 8, 4, 0, 4];

  internal static byte[] Decode(ReadOnlySpan<byte> data, byte[] previous, int width, int height, int method) {
    if (method == 12) {
      // FFmpeg uses the split-stream layout for method 12 as well. A valid split stream
      // must account for every byte; otherwise try ScummVM's older inline block layout.
      try {
        return _Split(data, previous, width, height);
      } catch (InvalidDataException) {
        return _Inline(data, previous, width, height);
      }
    }
    return _Split(data, previous, width, height);
  }

  private static byte[] _Split(ReadOnlySpan<byte> data, byte[] previous, int width, int height) {
    var blockCount = width / 4 * (height / 4);
    if (data.Length < 12 + blockCount)
      throw new InvalidDataException("Truncated DXA split block header.");
    var literalLength = BinaryPrimitives.ReadUInt32BigEndian(data);
    var motionLength = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
    var maskLength = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    if (12L + blockCount + literalLength + motionLength + maskLength != data.Length)
      throw new InvalidDataException("DXA block sections do not fit their decompressed frame.");
    var codes = new Cursor(data.Slice(12, blockCount));
    var offset = 12 + blockCount;
    var literals = new Cursor(data.Slice(offset, (int)literalLength));
    offset += (int)literalLength;
    var motions = new Cursor(data.Slice(offset, (int)motionLength));
    offset += (int)motionLength;
    var masks = new Cursor(data[offset..]);
    var result = (byte[])previous.Clone();

    for (var y = 0; y < height; y += 4)
      for (var x = 0; x < width; x += 4) {
        var opcode = codes.Byte();
        switch (opcode) {
          case 0 or 5:
            break;
          case 1 or >= 10 and <= 15:
            var mask = opcode == 1 ? masks.Word() : _ExpandMask(opcode, masks.Byte());
            _Masked(result, width, x, y, mask, ref literals);
            break;
          case 2:
            _Fill(result, width, x, y, 4, literals.Byte());
            break;
          case 3:
            _Raw(result, width, x, y, 4, ref literals);
            break;
          case 4:
            _Motion(result, previous, width, height, x, y, 4, motions.Byte());
            break;
          case 8:
            var sub = masks.Byte();
            for (var quadrant = 0; quadrant < 4; ++quadrant) {
              var sx = x + (quadrant & 1) * 2;
              var sy = y + (quadrant >> 1) * 2;
              switch ((sub >> (6 - quadrant * 2)) & 3) {
                case 0: break;
                case 1: _Fill(result, width, sx, sy, 2, literals.Byte()); break;
                case 2: _Motion(result, previous, width, height, sx, sy, 2, motions.Byte()); break;
                case 3: _Raw(result, width, sx, sy, 2, ref literals); break;
              }
            }
            break;
          case 32 or 33 or 34:
            var colors = literals.Take(opcode - 30);
            var bits = opcode == 32 ? 1 : 2;
            uint selections = bits == 1 ? masks.Word() : masks.DWord();
            for (var i = 0; i < 16; ++i) {
              var index = (int)(selections & (uint)((1 << bits) - 1));
              if (index >= colors.Length)
                throw new InvalidDataException("DXA block selects an absent color.");
              result[(y + i / 4) * width + x + i % 4] = colors[index];
              selections >>= bits;
            }
            break;
          default:
            throw new InvalidDataException($"Unknown DXA block opcode {opcode}.");
        }
      }

    if (!codes.Empty || !literals.Empty || !motions.Empty || !masks.Empty)
      throw new InvalidDataException("DXA block sections contain unused bytes.");
    return result;
  }

  private static byte[] _Inline(ReadOnlySpan<byte> data, byte[] previous, int width, int height) {
    var input = new Cursor(data);
    var result = (byte[])previous.Clone();
    for (var y = 0; y < height; y += 4)
      for (var x = 0; x < width; x += 4) {
        var opcode = input.Byte();
        switch (opcode) {
          case 0 or 5: break;
          case 1 or >= 10 and <= 15:
            var mask = opcode == 1 ? input.Word() : _ExpandMask(opcode, input.Byte());
            _Masked(result, width, x, y, mask, ref input);
            break;
          case 2: _Fill(result, width, x, y, 4, input.Byte()); break;
          case 3: _Raw(result, width, x, y, 4, ref input); break;
          case 4: _Motion(result, previous, width, height, x, y, 4, input.Byte()); break;
          default: throw new InvalidDataException($"Unknown DXA method 12 opcode {opcode}.");
        }
      }
    if (!input.Empty)
      throw new InvalidDataException("DXA inline block stream contains unused bytes.");
    return result;
  }

  private static int _ExpandMask(int opcode, byte value)
    => ((value & 0xF0) << _HighShifts[opcode - 10]) | ((value & 0x0F) << _LowShifts[opcode - 10]);

  private static void _Masked(byte[] target, int width, int x, int y, int mask, ref Cursor literals) {
    for (var i = 0; i < 16; ++i)
      if ((mask & (0x8000 >> i)) != 0)
        target[(y + i / 4) * width + x + i % 4] = literals.Byte();
  }

  private static void _Fill(byte[] target, int width, int x, int y, int size, byte value) {
    for (var row = 0; row < size; ++row)
      target.AsSpan((y + row) * width + x, size).Fill(value);
  }

  private static void _Raw(byte[] target, int width, int x, int y, int size, ref Cursor literals) {
    for (var row = 0; row < size; ++row)
      literals.Take(size).CopyTo(target.AsSpan((y + row) * width + x, size));
  }

  private static void _Motion(byte[] target, byte[] previous, int width, int height, int x, int y, int size, byte vector) {
    static int SignedNibble(int value) => (value & 8) == 0 ? value : 8 - value;
    var sx = x + SignedNibble(vector >> 4);
    var sy = y + SignedNibble(vector & 15);
    if (sx < 0 || sy < 0 || sx > width - size || sy > height - size)
      throw new InvalidDataException("DXA motion vector points outside its reference picture.");
    for (var row = 0; row < size; ++row)
      previous.AsSpan((sy + row) * width + sx, size).CopyTo(target.AsSpan((y + row) * width + x, size));
  }

  private ref struct Cursor(ReadOnlySpan<byte> data) {
    private ReadOnlySpan<byte> _remaining = data;
    internal bool Empty => this._remaining.IsEmpty;

    internal ReadOnlySpan<byte> Take(int length) {
      if (length < 0 || length > this._remaining.Length)
        throw new InvalidDataException("Truncated DXA block data.");
      var result = this._remaining[..length];
      this._remaining = this._remaining[length..];
      return result;
    }

    internal byte Byte() => this.Take(1)[0];
    internal ushort Word() => BinaryPrimitives.ReadUInt16BigEndian(this.Take(2));
    internal uint DWord() => BinaryPrimitives.ReadUInt32BigEndian(this.Take(4));
  }
}

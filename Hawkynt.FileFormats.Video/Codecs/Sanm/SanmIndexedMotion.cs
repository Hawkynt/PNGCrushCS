using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>State of the three full-canvas SMUSH motion codecs.</summary>
/// <remarks>Adapted from FFmpeg sanm.c; see adjacent notice.</remarks>
internal sealed class SanmIndexedMotion {

  private readonly int _canvasWidth;
  private readonly int _canvasHeight;
  private readonly int _capacity;
  private byte[] _current;
  private byte[] _reference1;
  private byte[] _reference2;
  private readonly byte[] _interpolation = new byte[65536];
  private int _previousSequence;

  public SanmIndexedMotion(int canvasWidth, int canvasHeight) {
    this._canvasWidth = canvasWidth;
    this._canvasHeight = canvasHeight;
    this._capacity = ((canvasWidth + 7) & ~7) * ((canvasHeight + 7) & ~7);
    this._current = new byte[this._capacity * 2];
    this._reference1 = new byte[this._capacity * 2];
    this._reference2 = new byte[this._capacity * 2];
  }

  public void Decode(int codec, ReadOnlySpan<byte> data, int width, int height, int left, int top, Span<byte> canvas) {
    var stride = codec == 37 ? (width + 3) & ~3 : (width + 7) & ~7;
    var alignedHeight = (height + (codec == 37 ? 3 : 7)) & ~(codec == 37 ? 3 : 7);
    _Require(stride <= ((this._canvasWidth + 7) & ~7) && alignedHeight <= ((this._canvasHeight + 7) & ~7), "motion geometry");

    switch (codec) {
      case 37:
        this._Decode37(data, stride, height, left, top, canvas);
        break;
      case 47:
        this._Decode47(data, stride, height, left, top, canvas);
        break;
      case 48:
        this._Decode48(data, stride, height, alignedHeight, left, top, canvas);
        break;
    }
  }

  private void _Decode37(ReadOnlySpan<byte> data, int stride, int height, int left, int top, Span<byte> canvas) {
    _Require(data.Length >= 16, "codec 37 header");
    var mode = data[0];
    var table = data[1];
    var sequence = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    var decodedSize = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[4..]), (uint)(stride * height));
    var flags = data[12];
    data = data[16..];
    _Require(table <= 2, "codec 37 motion table");

    if (((sequence & 1) != 0 || (flags & 1) == 0) && mode is not (0 or 2))
      (this._current, this._reference2) = (this._reference2, this._current);

    switch (mode) {
      case 0:
        _Require(data.Length >= stride * height, "codec 37 raw pixels");
        data[..(stride * height)].CopyTo(this._current);
        Array.Clear(this._reference2);
        break;
      case 2:
        _Rle(data, this._current.AsSpan(0, decodedSize));
        Array.Clear(this._reference2);
        break;
      case 1:
        var remaining = -1;
        var repeat = false;
        byte value = 0;
        for (var y = 0; y < height; y += 4)
          for (var x = 0; x < stride; x += 4) {
            var reuse = repeat;
            if (remaining < 0) {
              var opcode = _Byte(ref data);
              remaining = opcode >> 1;
              repeat = (opcode & 1) != 0;
              reuse = false;
            }
            if (!reuse) {
              value = _Byte(ref data);
              if (value == 0xFF) {
                --remaining;
                for (var row = 0; row < 4; ++row)
                  for (var column = 0; column < 4; ++column) {
                    if (remaining < 0) {
                      var opcode = _Byte(ref data);
                      remaining = opcode >> 1;
                      repeat = (opcode & 1) != 0;
                      if (repeat)
                        value = _Byte(ref data);
                    }
                    if (!repeat)
                      value = _Byte(ref data);
                    this._current[(y + row) * stride + x + column] = value;
                    --remaining;
                  }
                continue;
              }
            }
            this._Motion37(x, y, stride, height, table, value);
            --remaining;
          }
        break;
      case 3:
      case 4:
        var skip = 0;
        for (var y = 0; y < height; y += 4)
          for (var x = 0; x < stride; x += 4) {
            var offset = y * stride + x;
            if (skip > 0) {
              --skip;
              this._Copy(this._reference2, offset, offset, stride, 4);
              continue;
            }

            var code = _Byte(ref data);
            switch (code) {
              case 0xFF:
                this._Literal(ref data, offset, stride, 4);
                break;
              case 0xFE when (flags & 4) != 0:
                for (var row = 0; row < 4; row += 2)
                  for (var column = 0; column < 4; column += 2)
                    this._Fill(offset + row * stride + column, stride, 2, _Byte(ref data));
                break;
              case 0xFD when (flags & 4) != 0:
                this._Fill(offset, stride, 4, _Byte(ref data));
                break;
              default:
                this._Motion37(x, y, stride, height, table, code);
                if (mode == 4 && code == 0)
                  skip = _Byte(ref data);
                break;
            }
          }
        break;
      default:
        throw new NotSupportedException($"SMUSH codec 37 compression {mode} is not implemented.");
    }
    this._Blit(canvas, stride, height, left, top, (flags & 2) != 0, false);
  }

  private void _Motion37(int x, int y, int stride, int height, int table, int code) {
    var (dx, dy) = SanmBlockTables.Motion37(table, code);
    var offset = y * stride + x;
    var source = offset + dx + dy * stride;
    for (var row = 0; row < 4; ++row)
      for (var column = 0; column < 4; ++column) {
        var index = source + row * stride + column;
        this._current[offset + row * stride + column] = (uint)index < (uint)(height * stride)
          ? this._reference2[index] : (byte)0;
      }
  }

  private void _Decode47(ReadOnlySpan<byte> data, int stride, int height, int left, int top, Span<byte> canvas) {
    _Require(data.Length >= 26, "codec 47 header");
    var sequence = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var mode = data[2];
    var rotation = data[3];
    var flags = data[4];
    var colors = data[8..12];
    var first = data[12];
    var second = data[13];
    var decodedSize = BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
    data = data[26..];
    if ((flags & 1) != 0)
      this._ReadInterpolation(ref data);
    if (sequence == 0) {
      this._previousSequence = -1;
      this._reference1.AsSpan().Fill(first);
      this._reference2.AsSpan().Fill(second);
    }
    var consecutive = sequence == this._previousSequence + 1;
    switch (mode) {
      case 0:
        _Require(data.Length >= stride * height, "codec 47 raw pixels");
        data[..(stride * height)].CopyTo(this._current);
        break;
      case 1:
        this._Quarter(ref data, stride, height);
        break;
      case 2:
        if (consecutive)
          for (var y = 0; y < height; y += 8)
            for (var x = 0; x < stride; x += 8)
              this._Block47(ref data, colors, y * stride + x, stride, 8);
        break;
      case 3:
        this._reference2.CopyTo(this._current, 0);
        break;
      case 4:
        this._reference1.CopyTo(this._current, 0);
        break;
      case 5:
        if (decodedSize > (uint)(((this._canvasHeight + 7) & ~7) * stride))
          decodedSize = (uint)(height * stride);
        _Rle(data, this._current.AsSpan(0, (int)decodedSize));
        break;
      default:
        throw new NotSupportedException($"SMUSH codec 47 compression {mode} is not implemented.");
    }
    this._Blit(canvas, stride, height, left, top, false, false);
    if (consecutive && rotation != 0) {
      if (rotation == 2)
        (this._reference1, this._reference2) = (this._reference2, this._reference1);
      (this._current, this._reference2) = (this._reference2, this._current);
    }
    this._previousSequence = sequence;
  }

  private void _Block47(ref ReadOnlySpan<byte> data, ReadOnlySpan<byte> colors, int offset, int stride, int size) {
    var opcode = _Byte(ref data);
    switch (opcode) {
      case 0xFF when size > 2:
        var half = size / 2;
        this._Block47(ref data, colors, offset, stride, half);
        this._Block47(ref data, colors, offset + half, stride, half);
        this._Block47(ref data, colors, offset + half * stride, stride, half);
        this._Block47(ref data, colors, offset + half * (stride + 1), stride, half);
        break;
      case 0xFF:
        this._Literal(ref data, offset, stride, 2);
        break;
      case 0xFE:
        this._Fill(offset, stride, size, _Byte(ref data));
        break;
      case 0xFD:
        var glyph = SanmBlockTables.Glyph(_Byte(ref data), size == 8 ? 8 : 4);
        var foreground = _Byte(ref data);
        var background = _Byte(ref data);
        for (var row = 0; row < size; ++row)
          for (var col = 0; col < size; ++col)
            this._current[offset + row * stride + col] = glyph[row * size + col] != 0 ? foreground : background;
        break;
      case 0xFC:
        this._Copy(this._reference1, offset, offset, stride, size);
        break;
      case >= 0xF8:
        this._Fill(offset, stride, size, colors[opcode & 3]);
        break;
      default:
        var (dx, dy) = SanmBlockTables.Motion(opcode);
        var start = offset + dx + dy * stride;
        _Require(start >= 0 && start + (size - 1) * (stride + 1) < this._capacity, "codec 47 motion vector");
        this._Copy(this._reference2, start, offset, stride, size);
        break;
    }
  }

  private void _Decode48(ReadOnlySpan<byte> data, int stride, int height, int alignedHeight, int left, int top, Span<byte> canvas) {
    _Require(data.Length >= 16 && data[1] == 1, "codec 48 header/motion base");
    var mode = data[0];
    var sequence = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    var decodedSize = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[4..]), (uint)(stride * height));
    var flags = data[12];
    data = data[16..];
    if ((flags & 8) != 0)
      this._ReadInterpolation(ref data);
    if (sequence == 0)
      Array.Clear(this._reference2);
    switch (mode) {
      case 0:
        _Require(data.Length >= stride * height, "codec 48 raw pixels");
        data[..(stride * height)].CopyTo(this._current);
        break;
      case 2:
        _Rle(data, this._current.AsSpan(0, decodedSize));
        break;
      case 3:
        if (sequence == 0 || sequence == this._previousSequence + 1) {
          if ((sequence & 1) != 0 || (flags & 1) == 0 || (flags & 0x10) != 0)
            (this._current, this._reference2) = (this._reference2, this._current);
          for (var y = 0; y < height; y += 8)
            for (var x = 0; x < stride; x += 8)
              this._Block48(ref data, x, y, stride, alignedHeight);
        }
        break;
      case 5:
        this._Quarter(ref data, stride, height);
        break;
      case 6:
        break;
      default:
        throw new NotSupportedException($"SMUSH codec 48 compression {mode} is not implemented.");
    }
    this._previousSequence = sequence;
    this._Blit(canvas, stride, height, left, top, (flags & 2) != 0, (flags & 2) == 0 && (flags & 0x10) != 0);
  }

  private void _Block48(ref ReadOnlySpan<byte> data, int x, int y, int stride, int height) {
    var opcode = _Byte(ref data);
    var offset = y * stride + x;
    switch (opcode) {
      case 0xFF:
      case 0xFD:
      case 0xFA:
        Span<byte> block = stackalloc byte[16];
        if (opcode == 0xFA) {
          _Require(data.Length >= 16, "codec 48 scaled block");
          data[..16].CopyTo(block);
          data = data[16..];
        } else if (opcode == 0xFF) {
          block.Fill(_Byte(ref data));
          if (x > 0 && y > 0) {
            var above = this._current[offset - stride + 7];
            block[7] = this._Mix(above, block[15]);
            block[3] = this._Mix(above, block[7]);
            block[11] = this._Mix(block[15], block[7]);
            for (var row = 0; row < 4; ++row) {
              var prior = this._current[offset + (row == 0 ? 0 : row + 1) * stride - 1];
              var right = block[row * 4 + 3];
              var middle = this._Mix(prior, right);
              block[row * 4] = this._Mix(prior, middle);
              block[row * 4 + 1] = middle;
              block[row * 4 + 2] = this._Mix(right, middle);
            }
          }
        } else {
          block[5] = _Byte(ref data);
          block[7] = _Byte(ref data);
          block[13] = _Byte(ref data);
          block[15] = _Byte(ref data);
          if (x > 0 && y > 0) {
            block[1] = this._Mix(this._current[offset - stride + 3], block[5]);
            block[3] = this._Mix(this._current[offset - stride + 7], block[7]);
            block[9] = this._Mix(block[13], block[5]);
            block[11] = this._Mix(block[15], block[7]);
            for (var row = 0; row < 4; ++row) {
              var prior = this._current[offset + (row == 0 ? 0 : row + 1) * stride - 1];
              block[row * 4] = this._Mix(prior, block[row * 4 + 1]);
              block[row * 4 + 2] = this._Mix(block[row * 4 + 3], block[row * 4 + 1]);
            }
          } else {
            block[0] = block[1] = block[4] = block[5];
            block[2] = block[3] = block[6] = block[7];
            block[8] = block[9] = block[12] = block[13];
            block[10] = block[11] = block[14] = block[15];
          }
        }
        for (var row = 0; row < 4; ++row)
          for (var col = 0; col < 4; ++col)
            this._Fill(offset + row * 2 * stride + col * 2, stride, 2, block[row * 4 + col]);
        break;
      case 0xF7:
        this._Literal(ref data, offset, stride, 8);
        break;
      case 0xFE:
        this._Motion48(x, y, stride, height, 8, unchecked((short)_Word(ref data)));
        break;
      case 0xFC:
      case 0xFB:
      case 0xF9:
      case 0xF8:
        var size = opcode is 0xFC or 0xFB ? 4 : 2;
        for (var row = 0; row < 8; row += size)
          for (var col = 0; col < 8; col += size) {
            var motion = opcode is 0xFB or 0xF8 ? unchecked((short)_Word(ref data)) : _Vector48(_Byte(ref data), stride);
            this._Motion48(x + col, y + row, stride, height, size, motion);
          }
        break;
      default:
        this._Motion48(x, y, stride, height, 8, _Vector48(opcode, stride));
        break;
    }
  }

  private static int _Vector48(int code, int stride) {
    var (x, y) = SanmBlockTables.Motion37(0, code);
    return unchecked((short)(x + y * stride));
  }

  private void _Motion48(int x, int y, int stride, int height, int size, int motion) {
    if (motion < -x - y * stride || motion > stride - x - size + stride * (height - y - size))
      return;
    var offset = y * stride + x;
    this._Copy(this._reference2, offset + motion, offset, stride, size);
  }

  private byte _Mix(byte a, byte b) => this._interpolation[(a << 8) | b];

  private void _ReadInterpolation(ref ReadOnlySpan<byte> data) {
    _Require(data.Length >= 0x8080, "interpolation table");
    for (var a = 0; a < 256; ++a)
      for (var b = a; b < 256; ++b) {
        var value = _Byte(ref data);
        this._interpolation[(a << 8) | b] = this._interpolation[(b << 8) | a] = value;
      }
  }

  private void _Quarter(ref ReadOnlySpan<byte> data, int stride, int height) {
    _Require(data.Length >= stride / 2 * ((height + 1) / 2), "quarter-size pixels");
    for (var y = 1; y <= height; y += 2) {
      var offset = y * stride;
      var previous = _Byte(ref data);
      this._current[offset] = this._current[offset + 1] = previous;
      for (var x = 2; x < stride; x += 2) {
        var next = _Byte(ref data);
        this._current[offset + x] = this._Mix(previous, next);
        this._current[offset + x + 1] = next;
        previous = next;
      }
    }
    this._current.AsSpan(stride, stride).CopyTo(this._current);
    for (var y = 2; y < height - 1; y += 2)
      for (var x = 0; x < stride; ++x)
        this._current[y * stride + x] = this._Mix(this._current[(y - 1) * stride + x], this._current[(y + 1) * stride + x]);
  }

  private void _Blit(Span<byte> canvas, int stride, int height, int left, int top, bool transparent, bool interpolate) {
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < stride; ++x) {
        var dx = x + left;
        var dy = y + top;
        if ((uint)dx >= (uint)this._canvasWidth || (uint)dy >= (uint)this._canvasHeight)
          continue;
        var source = y * stride + x;
        var value = this._current[source];
        if (interpolate)
          value = this._Mix(value, this._reference2[source]);
        if (!transparent || value != 0)
          canvas[dy * this._canvasWidth + dx] = value;
      }
  }

  private void _Fill(int offset, int stride, int size, byte value) {
    for (var y = 0; y < size; ++y)
      this._current.AsSpan(offset + y * stride, size).Fill(value);
  }

  private void _Copy(byte[] source, int start, int end, int stride, int size) {
    for (var y = 0; y < size; ++y) {
      var from = start + y * stride;
      var to = end + y * stride;
      _Require(from >= 0 && from <= source.Length - size && to >= 0 && to <= this._current.Length - size, "motion block extent");
      source.AsSpan(from, size).CopyTo(this._current.AsSpan(to, size));
    }
  }

  private void _Literal(ref ReadOnlySpan<byte> data, int offset, int stride, int size) {
    _Require(data.Length >= size * size, "literal block");
    for (var y = 0; y < size; ++y) {
      data[..size].CopyTo(this._current.AsSpan(offset + y * stride, size));
      data = data[size..];
    }
  }

  private static void _Rle(ReadOnlySpan<byte> data, Span<byte> output) {
    while (!output.IsEmpty) {
      var code = _Byte(ref data);
      var length = (code >> 1) + 1;
      _Require(length <= output.Length, "RLE length");
      if ((code & 1) != 0)
        output[..length].Fill(_Byte(ref data));
      else {
        _Require(data.Length >= length, "RLE literals");
        data[..length].CopyTo(output);
        data = data[length..];
      }
      output = output[length..];
    }
  }

  private static byte _Byte(ref ReadOnlySpan<byte> data) {
    _Require(!data.IsEmpty, "motion opcode");
    var value = data[0];
    data = data[1..];
    return value;
  }

  private static ushort _Word(ref ReadOnlySpan<byte> data) {
    _Require(data.Length >= 2, "motion word");
    var value = BinaryPrimitives.ReadUInt16LittleEndian(data);
    data = data[2..];
    return value;
  }

  private static void _Require(bool condition, string field) {
    if (!condition)
      throw new InvalidDataException($"Invalid or truncated SMUSH {field}.");
  }
}

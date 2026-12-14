using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Mts2;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Microsoft Expression Encoder Screen into native YUV444 samples.</summary>
/// <remarks>Converted from FFmpeg mss4.c, copyright (c) 2012 Konstantin Shishkov, LGPL-2.1-or-later.</remarks>
public sealed class Mts2VideoDecoder : IVideoCodecDecoder<Mts2VideoDecoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MTS2");
  private readonly int _width;
  private readonly int _height;
  private readonly int _stride;
  private readonly int _rows;
  private byte[][]? _reference;

  private Mts2VideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._stride = (width + 15) & ~15;
    this._rows = (height + 15) & ~15;
  }

  public static string CodecName => "MS Expression Encoder Screen";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  internal static void ValidateSize(int width, int height) {
    if (width is < 1 or > 65535 || height is < 1 or > 65535 ||
        (long)((width + 15) & ~15) * ((height + 15) & ~15) > 67108864)
      throw new NotSupportedException($"MTS2 picture dimensions {width}x{height} exceed the supported allocation limit.");
  }

  public static Mts2VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not MTS2 video.");
    ValidateSize(stream.Width, stream.Height);
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      frame = this._Picture();
      return true;
    }

    if (data.Length < 8)
      throw new InvalidDataException("MTS2 truncated frame header.");
    var width = BinaryPrimitives.ReadUInt16BigEndian(data);
    var height = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    var quality = data[6];
    var type = data[7];
    if (width == 0 || width > this._width || height != this._height || quality is < 1 or > 100 || type > 2)
      throw new InvalidDataException("MTS2 invalid frame geometry, quality or type.");
    if (type == 2) {
      frame = this._Picture();
      return true;
    }

    if (type == 1 && this._reference == null)
      throw new InvalidDataException("MTS2 inter frame without reference.");
    var blockColumns = (width + 15) / 16;
    var blockRows = this._rows / 16;
    if ((long)(data.Length - 8) * 8 < (long)blockColumns * blockRows)
      throw new InvalidDataException("MTS2 packet cannot contain its stated number of macroblocks.");
    var size = this._stride * this._rows;
    var preserve = this._reference != null && (type == 1 || blockColumns < this._stride / 16);
    var planes = new byte[3][];
    for (var c = 0; c < 3; ++c)
      planes[c] = preserve ? (byte[])this._reference![c].Clone() : new byte[size];

    var bits = new Mts2Syntax.Bits(data[8..].ToArray());
    var vectors = new int[3,4];
    var previousDc = new[] { new int[this._stride / 8], new int[this._stride / 16], new int[this._stride / 16] };
    var cache = new int[4,3];
    for (var y = 0; y < blockRows; ++y) {
      Array.Clear(cache);
      for (var x = 0; x < blockColumns; ++x) {
        var mode = bits.Read() == 0 ? 0 : bits.Read() + 1;
        switch (mode) {
          case 0:
            if (type == 0)
              throw new InvalidDataException("MTS2 skip block in intra frame.");
            break;
          case 1:
            this._Dct(bits, planes, previousDc, cache, x, y, quality);
            break;
          case 2:
            this._Vector(bits, planes, vectors, x, y, quality);
            break;
        }

        if (mode == 1)
          continue;
        cache[0,2] = previousDc[0][x * 2 + 1];
        cache[0,0] = cache[1,2] = cache[1,0] = 0;
        previousDc[0][x * 2] = previousDc[0][x * 2 + 1] = 0;
        for (var c = 1; c < 3; ++c) {
          cache[c + 1,2] = previousDc[c][x];
          cache[c + 1,0] = previousDc[c][x] = 0;
        }
      }
    }

    this._reference = planes;
    frame = this._Picture();
    return true;
  }

  private RawImage _Picture() {
    var planes = this._reference ?? throw new InvalidDataException("MTS2 repeat frame without reference.");
    return RawImageFactory.FromYuv444P8(this._width, this._height, planes[0], this._stride,
      planes[1], planes[2], this._stride, colorInfo: RawImageColorInfo.Bt601Limited);
  }

  private void _Dct(Mts2Syntax.Bits bits, byte[][] planes, int[][] previousDc, int[,] cache, int x, int y, int quality) {
    for (var c = 0; c < 3; ++c) {
      var units = c == 0 ? 2 : 1;
      var scale = c == 0 ? 1 : 2;
      var kind = c == 0 ? 0 : 1;
      var quant = c == 0 ? Mts2Syntax.Quant0 : Mts2Syntax.Quant1;
      var ac = c == 0 ? Mts2Syntax.Ac0 : Mts2Syntax.Ac1;
      for (var j = 0; j < units; ++j)
        for (var i = 0; i < units; ++i) {
          var bx = x * units + i;
          var by = y * units + j;
          var row = c == 0 ? j : c + 1;
          cache[row,1] = cache[row,2];
          cache[row,2] = previousDc[c][bx];
          var dc = Mts2Syntax.Coefficient(bits, Mts2Syntax.Dc[kind].Read(bits));
          if (by != 0) {
            var top = cache[row,2];
            var left = cache[row,0];
            var corner = cache[row,1];
            dc += bx == 0 ? top : Math.Abs((long)top - corner) <= Math.Abs((long)left - corner) ? left : top;
          } else if (bx != 0)
            dc += cache[row,0];

          cache[row,0] = previousDc[c][bx] = dc;
          var block = new int[64];
          block[0] = unchecked(dc * Mts2Syntax.Quantize(quant[0], quality));
          var position = 1;
          while (position < 64) {
            var symbol = ac.Read(bits);
            if (symbol == 0)
              break;
            if (symbol == 0xF0) {
              position += 16;
              if (position > 64)
                throw new InvalidDataException("MTS2 DCT zero run exceeds block.");
              continue;
            }

            position += symbol >> 4;
            if (position >= 64)
              throw new InvalidDataException("MTS2 DCT run exceeds block.");
            var index = Mts2Syntax.Zigzag[position++];
            block[index] = Mts2Syntax.Coefficient(bits, symbol & 15) * Mts2Syntax.Quantize(quant[index], quality);
          }

          Mts2Syntax.Inverse(block);
          for (var dy = 0; dy < 8 * scale; ++dy)
            for (var dx = 0; dx < 8 * scale; ++dx)
              planes[c][(y * 16 + j * 8 + dy) * this._stride + x * 16 + i * 8 + dx] =
                (byte)block[(dy / scale) * 8 + dx / scale];
        }
    }
  }

  private void _Vector(Mts2Syntax.Bits bits, byte[][] planes, int[,] vectors, int x, int y, int quality) {
    var lengths = new int[3];
    var selectors = new int[3];
    var literals = new int[3];
    var above = new int[16];
    var second = 0;
    var previousSplit = 0;
    var shift = quality == 100 ? 0 : 2;
    for (var c = 0; c < 3; ++c) {
      var unary = 0;
      while (unary < 3 && bits.Read() != 0)
        ++unary;
      var kind = c == 0 ? 0 : 1;
      lengths[c] = Mts2Syntax.VectorLengths[kind][unary];
      for (var i = 0; i < lengths[c]; ++i)
        vectors[c,i] = (vectors[c,i] + Mts2Syntax.Coefficient(bits, Mts2Syntax.Vector[kind].Read(bits))) & 255;
    }

    void Unpack(int packed) {
      for (var c = 0; c < 3; ++c)
        selectors[c] = (packed >> (c * 3)) & 7;
    }

    int Pack() => selectors[0] | selectors[1] << 3 | selectors[2] << 6;

    void Change() {
      var changed = false;
      for (var c = 2; c >= 0; --c) {
        var length = lengths[c];
        if (length == 1) {
          selectors[c] = 0;
          continue;
        }

        if ((c == 0 && !changed) || bits.Read() != 0) {
          var old = selectors[c];
          var value = length == 2 ? 1 - old : bits.Read(length - 2);
          if (length > 2 && value >= old)
            ++value;
          selectors[c] = value;
          changed = true;
        }
      }
    }

    void Paint(int c, int row, int col) {
      var selector = selectors[c];
      int value;
      if (selector < lengths[c])
        value = vectors[c,selector];
      else {
        if (bits.Read() != 0)
          literals[c] = bits.Read(8 - shift) << shift;
        value = literals[c];
      }
      planes[c][(y * 16 + row) * this._stride + x * 16 + col] = (byte)value;
    }

    for (var row = 0; row < 16; ++row) {
      if (bits.Read() != 0) {
        int mode, split = 0;
        if (bits.Read() != 0) {
          above[0] = 0;
          Unpack(0);
          mode = 2;
        } else {
          mode = bits.Read();
          if (mode == 1)
            split = bits.Read(4);
        }

        for (var col = 0; col < 16; ++col) {
          if (mode <= 1) {
            Unpack(above[col]);
            if (mode == 1 && col == split)
              Change();
          } else if (bits.Read() != 0)
            Change();
          for (var c = 0; c < 3; ++c)
            Paint(c, row, col);
          above[col] = Pack();
        }
      } else {
        if (bits.Read() != 0) {
          var next = bits.Read(4);
          previousSplit = next >= previousSplit ? next + 1 : next;
        }
        var split = previousSplit;
        if (split != 0) {
          Unpack(above[0]);
          for (var c = 0; c < 3; ++c)
            for (var col = 0; col < split; ++col)
              Paint(c, row, col);
          Array.Fill(above, Pack(), 0, split);
        }
        if (split == 16)
          continue;
        Unpack(second);
        if (bits.Read() != 0) {
          Change();
          second = Pack();
        }
        for (var c = 0; c < 3; ++c)
          for (var col = split; col < 16; ++col)
            Paint(c, row, col);
        Array.Fill(above, Pack(), split, 16 - split);
      }
    }
  }
}

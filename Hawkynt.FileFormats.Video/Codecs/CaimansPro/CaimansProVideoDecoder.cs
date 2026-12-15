using System;
using System.IO;
using FileFormat.Core;
using static FileFormat.Codecs.CaimansProSyntax;

namespace FileFormat.Codecs;

/// <summary>Decodes individual Caimans Pro pictures using tables supplied by the source cartridge.</summary>
/// <remarks>Adapted from mobipeg's libavcodec/caimansprodec.c (LGPL-2.1-or-later).
/// ROM code is never executed. Pictures are returned as native planar YUV 4:1:0.</remarks>
public sealed class CaimansProVideoDecoder : IVideoCodecDecoder<CaimansProVideoDecoder> {

  private static readonly int[] _LEAF_WIDTH = [4, 4, 8, 8, 16, 0];
  private static readonly int[] _LEAF_HEIGHT = [2, 4, 4, 8, 8, 0];
  private readonly CaimansProSyntax _syntax;
  private byte[] _reference = new byte[BufferSize];
  private int _width;
  private int _height;

  private CaimansProVideoDecoder(MediaStreamInfo stream) => this._syntax = new(stream.CodecPrivateData);

  public static string CodecName => "Caimans Pro GBA Video";

  public static bool Accepts(MediaStreamInfo stream) => CaimansProSyntax.Accepts(stream);

  public static CaimansProVideoDecoder Create(MediaStreamInfo stream) {
    Validate(stream);
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.IsEmpty) {
      Require(this._width != 0, "repeat before intra picture");
      frame = this._Snapshot();
      return true;
    }

    this._ReadPicture(packet.Data.Span, reconstruct: true);
    frame = this._Snapshot();
    return true;
  }

  /// <summary>Walks syntax only to locate a picture in a lengthless cartridge chunk.</summary>
  internal (int Length, bool IsKeyFrame, int Width, int Height) MeasurePicture(ReadOnlySpan<byte> source)
    => this._ReadPicture(source, reconstruct: false);

  private (int Length, bool IsKeyFrame, int Width, int Height) _ReadPicture(ReadOnlySpan<byte> source, bool reconstruct) {
    Require(source.Length >= 4, "picture header");
    var probe = new Bits(source);
    var descrambled = probe.Peek(22) == 0x20 ? null : Descramble(source);
    var bits = new Bits(descrambled == null ? source : descrambled.AsSpan());
    var (intra, width, height) = ReadHeader(ref bits, this._width, this._height);
    var candidate = !reconstruct ? Array.Empty<byte>() : intra ? new byte[BufferSize] : (byte[])this._reference.Clone();
    for (var p = 0; p < 3; ++p) {
      var (offset, w, h) = Plane(p, width, height);
      var stride = Align(w);
      var rows = Align(h);
      if (intra) {
        for (var y = 0; y < rows; y += 16)
          for (var x = 0; x < stride; x += 16)
            this._Block(ref bits, candidate, offset + y * stride + x, stride, true);
      } else
        this._InterPlane(ref bits, candidate, offset, stride, rows);
    }

    var extent = 4L * ((bits.Position + 55L) / 32);
    if (reconstruct)
      Require(source.Length <= extent, "packet contains more than one picture");
    else
      Require(extent <= source.Length, "truncated picture lookahead at chunk boundary");
    this._width = width;
    this._height = height;
    if (reconstruct)
      this._reference = candidate;
    return ((int)Math.Min(extent, source.Length), intra, width, height);
  }

  private RawImage _Snapshot() {
    var chroma = ((this._width + 3) / 4) * ((this._height + 3) / 4);
    var pixels = new byte[this._width * this._height + 2 * chroma];
    var target = 0;
    for (var p = 0; p < 3; ++p) {
      var (offset, w, h) = Plane(p, this._width, this._height);
      var stride = Align(w);
      for (var y = 0; y < h; ++y) {
        this._reference.AsSpan(offset + y * stride, w).CopyTo(pixels.AsSpan(target));
        target += w;
      }
    }
    return new() { Width = this._width, Height = this._height, Format = PixelFormat.Yuv410P8, PixelData = pixels };
  }

  private void _Block(ref Bits bits, Span<byte> target, int offset, int stride, bool intra) {
    Span<int> nodes = stackalloc int[64];
    nodes[0] = offset;
    var head = 0;
    var tail = 1;
    var boundary = 1;
    var level = 5;
    while (head < tail) {
      if (head == boundary && level > 0) {
        --level;
        boundary = tail;
      }
      var origin = nodes[head++];
      if (level > 0 && bits.Read(1) != 0) {
        Require(tail <= nodes.Length - 2, "subdivision tree");
        var delta = (level & 1) != 0 ? stride << ((level >> 1) + 1) : 1 << ((level >> 1) + 1);
        nodes[tail++] = origin;
        nodes[tail++] = origin + delta;
      } else
        this._Leaf(ref bits, target, origin, stride, level, intra);
    }
  }

  private void _Leaf(ref Bits bits, Span<byte> target, int offset, int stride, int level, bool intra) {
    var width = _LEAF_WIDTH[level];
    var height = _LEAF_HEIGHT[level];
    var mode = this._syntax.ReadMode(ref bits, intra, level);
    if (mode == -1) {
      if (intra && !target.IsEmpty)
        _Fill(target, offset, stride, width == 0 ? 16 : width, height == 0 ? 16 : height, 0);
      return;
    }
    var value = this._syntax.ReadValue(ref bits, intra);
    if (mode == 0 && intra) {
      if (!target.IsEmpty)
        _Fill(target, offset, stride, width == 0 ? 16 : width, height == 0 ? 16 : height, (byte)value);
      return;
    }

    Span<int> indices = stackalloc int[6];
    ReadOnlySpan<byte> book = default;
    var area = width * height;
    if (mode != 0) {
      book = this._syntax.Book(intra, level, area);
      for (var layer = 0; layer < mode; ++layer)
        indices[layer] = (16 * layer + (int)bits.Read(4)) * area;
    }
    if (target.IsEmpty)
      return;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var index = offset + y * stride + x;
        var sum = value + (intra ? 0 : target[index]);
        for (var layer = 0; layer < mode; ++layer)
          sum += unchecked((sbyte)book[indices[layer] + y * width + x]);
        target[index] = (byte)Math.Clamp(sum, 0, 255);
      }
  }

  private static void _Fill(Span<byte> target, int offset, int stride, int width, int height, byte value) {
    for (var y = 0; y < height; ++y)
      target.Slice(offset + y * stride, width).Fill(value);
  }

  private readonly record struct Motion(int X, int Y);

  private Motion _Vector(ref Bits bits, Motion a, Motion b, Motion c)
    => new(_Wrap(_Median(a.X, b.X, c.X) + this._syntax.ReadMotion(ref bits)),
      _Wrap(_Median(a.Y, b.Y, c.Y) + this._syntax.ReadMotion(ref bits)));

  private static int _Median(int a, int b, int c) => a + b + c - Math.Min(a, Math.Min(b, c)) - Math.Max(a, Math.Max(b, c));
  private static int _Wrap(int value) => ((value + 32) & 63) - 32;

  private void _InterPlane(ref Bits bits, Span<byte> target, int offset, int stride, int height) {
    Span<Motion> top = stackalloc Motion[32];
    top.Clear();
    for (var y = 0; y < height; y += 16) {
      Motion left = default;
      for (var x = 0; x < stride; x += 16) {
        var col = x >> 3;
        var type = this._syntax.ReadMacroblock(ref bits);
        if (type is 0 or 3) {
          top[col] = top[col + 1] = left = default;
          if (type == 0)
            this._MotionCopy(target, offset, stride, x, y, default, 16);
          else
            this._Block(ref bits, target, offset + y * stride + x, stride, true);
          continue;
        }

        var a = this._Vector(ref bits, left, y == 0 ? left : top[col], y == 0 ? left : top[col + 2]);
        if (type == 1) {
          top[col] = top[col + 1] = left = a;
          this._MotionCopy(target, offset, stride, x, y, a, 16);
        } else {
          var b = this._Vector(ref bits, a, y == 0 ? a : top[col + 1], y == 0 ? a : top[col + 2]);
          left = b;
          var d = this._Vector(ref bits, a, left, col == 0 ? default : top[col - 1]);
          top[col] = d;
          var e = this._Vector(ref bits, a, left, top[col]);
          top[col + 1] = e;
          this._MotionCopy(target, offset, stride, x, y, a, 8);
          this._MotionCopy(target, offset, stride, x + 8, y, b, 8);
          this._MotionCopy(target, offset, stride, x, y + 8, d, 8);
          this._MotionCopy(target, offset, stride, x + 8, y + 8, e, 8);
        }
        this._Block(ref bits, target, offset + y * stride + x, stride, false);
      }
    }
  }

  private int _ReferenceAt(int index) {
    Require((uint)index < BufferSize, "motion reference outside framebuffer");
    return this._reference[index];
  }

  private void _MotionCopy(Span<byte> target, int offset, int stride, int x, int y, Motion vector, int size) {
    if (target.IsEmpty)
      return;
    var mx = x + (vector.X >> 1) < 0 ? 0 : vector.X;
    var my = y + (vector.Y >> 1) < 0 ? 0 : vector.Y;
    for (var row = 0; row < size; ++row) {
      var source = offset + (y + row + (my >> 1)) * stride + x + (mx >> 1);
      var dest = offset + (y + row) * stride + x;
      for (var col = 0; col < size; ++col) {
        var index = source + col;
        var a = this._ReferenceAt(index);
        if ((mx & 1) != 0 && (my & 1) != 0)
          a = (a + this._ReferenceAt(index + 1) + this._ReferenceAt(index + stride) + this._ReferenceAt(index + stride + 1) + 2) >> 2;
        else if ((mx & 1) != 0)
          a = (a + this._ReferenceAt(index + 1) + 1) >> 1;
        else if ((my & 1) != 0)
          a = (a + this._ReferenceAt(index + stride) + 1) >> 1;
        else if (size == 8 && (source & 3) != 0 && col == 6)
          a = this._ReferenceAt(source + 5);
        target[dest + col] = (byte)a;
      }
    }
  }
}

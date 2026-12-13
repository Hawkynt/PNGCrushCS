using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.HuffYuv;
using FileFormat.Core;
using static FileFormat.Codecs.MotionPixelsCoding;

namespace FileFormat.Codecs;

/// <summary>Writes RGB555 colour rectangles and adaptive delta pictures in the Motion Pixels packet dialect.</summary>
/// <remarks>Independent pictures use exact quantized fills when the rectangle counts allow it.
/// Dense pictures fall back to a fixed eight-symbol Huffman tree and predictive quantization.
/// Native MVI wrapping and independent decoder verification are not yet established.</remarks>
[VerifiedBy()]
public sealed class MotionPixelsVideoEncoder : IVideoCodecEncoder<MotionPixelsVideoEncoder> {
  private static readonly int[] _Symbols = [0, 2, 4, 6, 7, 9, 11, 14];
  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;

  public static string CodecName => "Motion Pixels Video";
  public static CodecTag Codec => CodecTag.FromCharacters("MVI1");
  public static bool Accepts(MediaStreamInfo stream) => stream.Kind == MediaStreamKind.Video
    && (MotionPixelsVideoDecoder.IsTag(stream.Codec) || MotionPixelsVideoDecoder.IsTag(stream.Handler)
      || string.Equals(stream.CodecId, "motionpixels", StringComparison.OrdinalIgnoreCase));

  public static MotionPixelsVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    ValidateSize(stream.Width, stream.Height);
    if (stream.Kind != MediaStreamKind.Video || stream.BitsPerPixel is not (0 or 15 or 16))
      throw new NotSupportedException("Motion Pixels writes RGB555 video only.");
    return new(stream);
  }

  private MotionPixelsVideoEncoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    var tag = MotionPixelsVideoDecoder.IsTag(stream.Codec) ? stream.Codec
      : MotionPixelsVideoDecoder.IsTag(stream.Handler) ? stream.Handler : Codec;
    var format = new byte[42];
    BinaryPrimitives.WriteUInt32LittleEndian(format, 40);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), this._width);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), this._height);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(14), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(16), tag.Value);
    format[40] = 5;

    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = tag, Handler = tag,
      CodecId = "V_MS/VFW/FOURCC", Width = this._width, Height = this._height, BitsPerPixel = 16,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      CodecPrivateData = format, Language = stream.Language, Name = stream.Name,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("Motion Pixels source geometry or pixel data is invalid.");
    var rgb = frame.ToRgb24();
    var colors = new ushort[this._width * this._height];
    for (var i = 0; i < colors.Length; ++i)
      colors[i] = (ushort)(((rgb[i * 3] >> 3) << 10) | ((rgb[i * 3 + 1] >> 3) << 5) | (rgb[i * 3 + 2] >> 3));
    var data = this._Fill(colors) ?? this._Delta(colors);
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private readonly record struct Rectangle(int Offset, int Width, int Height, ushort Color);

  private byte[]? _Fill(ushort[] colors) {
    var large = new List<Rectangle>();
    var small = new List<Rectangle>();
    var visited = new bool[colors.Length];
    for (var y = 0; y < this._height; ++y)
      for (var x = 0; x < this._width; ++x) {
        var offset = y * this._width + x;
        if (visited[offset])
          continue;
        var color = colors[offset];
        var w = 1;
        while (w < 256 && x + w < this._width && !visited[offset + w] && colors[offset + w] == color)
          ++w;
        var h = 1;
        while (h < 256 && y + h < this._height) {
          var row = offset + h * this._width;
          var matches = true;
          for (var dx = 0; dx < w; ++dx)
            if (visited[row + dx] || colors[row + dx] != color) {
              matches = false;
              break;
            }
          if (!matches)
            break;
          ++h;
        }
        for (var dy = 0; dy < h; ++dy)
          visited.AsSpan(offset + dy * this._width, w).Fill(true);

        var rect = new Rectangle(offset, w, h, color);
        if (w <= 16 && h <= 16 && small.Count < 4095)
          small.Add(rect);
        else if (large.Count < 4095)
          large.Add(rect);
        else
          return null;
      }

    var writer = new HuffYuvBitWriter(64);
    writer.Write((uint)large.Count, 12);
    writer.Write((uint)small.Count, 12);
    foreach (var rect in large)
      this._WriteRectangle(writer, rect, 8);
    foreach (var rect in small)
      this._WriteRectangle(writer, rect, 4);
    writer.Write(0, 4);
    return writer.End();
  }

  private void _WriteRectangle(HuffYuvBitWriter writer, Rectangle rect, int bits) {
    writer.Write((uint)rect.Offset, OffsetBits(this._width, this._height));
    writer.Write((uint)(rect.Width - 1), bits);
    writer.Write((uint)(rect.Height - 1), bits);
    writer.Write(rect.Color, 15);
  }

  private byte[] _Delta(ushort[] colors) {
    var writer = new HuffYuvBitWriter(64);
    writer.Write(0, 24); // no rectangles; the origin is a separate seed
    writer.Write(8, 4);
    writer.Write(colors[0], 15);
    writer.Write(3, 4);
    for (var i = _Symbols.Length - 1; i >= 0; --i)
      writer.Write((uint)_Symbols[i], 4);
    _WriteTree(writer, 3);

    // In the reference dialect the size is a nonzero delta-bundle gate, not a read boundary.
    // State the number of packed bytes, saturated at the largest representable value.
    var chromaRows = (this._height - 1) / 4;
    var chromaCols = (this._width - 1) / 4;
    var count = (long)colors.Length - 1 + 2L * (chromaRows + (chromaRows + 1L) * chromaCols);
    writer.Write((uint)Math.Min(0x3FFFF, (count * 3 + 7) / 8), 18);

    var vertical = new Yuv[this._height];
    var horizontal = new Yuv[((this._width + 3) / 4) * ((this._height + 3) / 4)];
    var seed = Inverse[colors[0]];
    var p = seed;
    var sy = 1;
    var sv = 1;
    var su = 1;
    for (var y = 1; y < this._height; ++y) {
      var target = Inverse[colors[y * this._width]];
      p.Y = _WriteGradient(writer, p.Y, target.Y, ref sy, 0, 31);
      if ((y & 3) == 0) {
        p.V = _WriteGradient(writer, p.V, target.V, ref sv, -16, 15);
        p.U = _WriteGradient(writer, p.U, target.U, ref su, -16, 15);
      }
      vertical[y] = p;
    }
    vertical[0] = seed;

    for (var parity = 0; parity < 2; ++parity)
      for (var y = parity; y < this._height; y += 2) {
        p = vertical[y];
        sy = sv = su = 1;
        for (var x = 1; x < this._width; ++x) {
          var target = Inverse[colors[y * this._width + x]];
          p.Y = _WriteGradient(writer, p.Y, target.Y, ref sy, 0, 31);
          if ((x & 3) == 0) {
            var index = ((y / 4) * this._width + x) / 4;
            if ((y & 3) == 0) {
              p.V = _WriteGradient(writer, p.V, target.V, ref sv, -16, 15);
              p.U = _WriteGradient(writer, p.U, target.U, ref su, -16, 15);
              horizontal[index] = p;
            } else {
              p.V = horizontal[index].V;
              p.U = horizontal[index].U;
            }
          }
        }
      }
    return writer.End();
  }

  private static void _WriteTree(HuffYuvBitWriter writer, int depth) {
    writer.Write(depth == 0 ? 0u : 1u, 1);
    if (depth == 0)
      return;
    _WriteTree(writer, depth - 1);
    _WriteTree(writer, depth - 1);
  }

  private static int _WriteGradient(HuffYuvBitWriter writer, int current, int target, ref int scale, int min, int max) {
    var best = 0;
    var error = int.MaxValue;
    for (var i = 0; i < _Symbols.Length; ++i) {
      var candidate = Math.Clamp(current + (_Symbols[i] - 7) * scale, min, max);
      var distance = Math.Abs(candidate - target);
      if (distance < error) {
        best = i;
        error = distance;
      }
    }
    writer.Write((uint)best, 3);
    return Gradient(current, _Symbols[best], ref scale, min, max);
  }
}

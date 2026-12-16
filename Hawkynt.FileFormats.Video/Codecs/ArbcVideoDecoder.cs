using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Gryphon's Anim Compressor (ARBC) RGB24 colour-mask tiles over the previous picture.</summary>
/// <remarks>
/// Adapted from FFmpeg libavcodec/arbc.c, copyright (c) 2019 Paul B Mahol, LGPL-2.1-or-later.
/// All five tile resolutions are read; uncovered pixels initially are black and subsequently retain
/// their previous colour. Empty pictures do not produce a new frame. Truncation is rejected atomically.
/// See the ARBC codec specification and attribution notice for provenance.
/// </remarks>
public sealed class ArbcVideoDecoder : IVideoCodecDecoder<ArbcVideoDecoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("ARBC");
  private readonly int _width;
  private readonly int _height;
  private byte[] _previous;

  private ArbcVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._previous = new byte[width * height * 3];
  }

  public static string CodecName => "Gryphon Software ARBC";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static ArbcVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("ARBC requires an ARBC video stream.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > 64_000_000)
      throw new NotSupportedException($"ARBC picture geometry {stream.Width}x{stream.Height} is outside the supported positive 64 million pixel limit.");
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = default!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      return false;

    _Require(data, 10);
    var segments = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
    data = data[10..];
    if (segments == 0)
      return false;

    _Require(data, segments * 7);
    var canvas = (byte[])this._previous.Clone();
    for (var segment = 0; segment < segments; ++segment) {
      _Require(data, 7);
      var red = data[0];
      var green = data[2];
      var blue = data[4];
      var flags = data[6];
      data = data[7..];

      for (var level = 4; level >= 0; --level) {
        if ((flags & (1 << level)) == 0)
          continue;

        var size = 4 << (2 * level);
        _Require(data, 2);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data);
        data = data[2..];
        if (count > (long)(this._width / size + 1) * (this._height / size + 1))
          throw new InvalidDataException("ARBC tile count exceeds the picture geometry.");
        _Require(data, count * 4);

        for (var tile = 0; tile < count; ++tile) {
          var y = data[0] * size;
          var x = data[1] * size;
          var mask = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
          data = data[4..];
          this._Paint(canvas, x, y, size / 4, mask, red, green, blue);
        }
      }
    }

    this._previous = canvas;
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Rgb24,
      PixelData = (byte[])canvas.Clone(),
    };
    return true;
  }

  private void _Paint(byte[] canvas, int x, int y, int step, ushort mask, byte red, byte green, byte blue) {
    for (var bit = 0; bit < 16; ++bit) {
      if ((mask & (0x8000 >> bit)) == 0)
        continue;

      var left = x + (bit % 4) * step;
      var bottom = y + (bit / 4) * step;
      var right = Math.Min(left + step, this._width);
      var top = Math.Min(bottom + step, this._height);
      if (left >= right || bottom >= top)
        continue;

      for (var row = bottom; row < top; ++row) {
        var offset = ((this._height - 1 - row) * this._width + left) * 3;
        for (var column = left; column < right; ++column) {
          canvas[offset++] = red;
          canvas[offset++] = green;
          canvas[offset++] = blue;
        }
      }
    }
  }

  private static void _Require(ReadOnlySpan<byte> data, int length) {
    if (data.Length < length)
      throw new InvalidDataException("Truncated ARBC header, colour segment or tile record.");
  }
}

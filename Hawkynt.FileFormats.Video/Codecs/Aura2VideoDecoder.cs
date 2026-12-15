using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes independent Auravision Aura 2 (AUR2) frames to planar eight-bit YUV 4:2:2.</summary>
/// <remarks>Adapted from FFmpeg libavcodec/aura.c, LGPL-2.1-or-later. See Codecs/Aura2 for the notice and specification.</remarks>
public sealed class Aura2VideoDecoder : IVideoCodecDecoder<Aura2VideoDecoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("AUR2");
  private readonly int _width;
  private readonly int _height;
  private readonly int _samples;

  private Aura2VideoDecoder(MediaStreamInfo stream) {
    this._samples = ValidateGeometry(stream);
    this._width = stream.Width;
    this._height = stream.Height;
  }

  public static string CodecName => "Auravision Aura 2";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static Aura2VideoDecoder Create(MediaStreamInfo stream) => new(stream);

  internal static int ValidateGeometry(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Width <= 0 || stream.Height <= 0)
      throw new NotSupportedException("AUR2 requires a video stream with positive dimensions.");
    if ((stream.Width & 3) != 0)
      throw new NotSupportedException($"AUR2 width {stream.Width} must be divisible by four.");
    var samples = (long)stream.Width * stream.Height;
    if (samples > Array.MaxLength / 2)
      throw new NotSupportedException("AUR2 frame exceeds the maximum managed buffer size.");
    return (int)samples;
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      frame = null!;
      return false;
    }
    if (data.Length != 48 + this._samples)
      throw new InvalidDataException($"AUR2 packet has {data.Length} bytes; expected {48 + this._samples}.");

    var deltas = data.Slice(16, 16);
    var pixels = new byte[this._samples * 2];
    var luma = pixels.AsSpan(0, this._samples);
    var cb = pixels.AsSpan(this._samples, this._samples / 2);
    var cr = pixels.AsSpan(this._samples + this._samples / 2);
    var chromaWidth = this._width / 2;

    for (var row = 0; row < this._height; ++row) {
      var line = data.Slice(48 + row * this._width, this._width);
      var y = luma.Slice(row * this._width, this._width);
      var u = cb.Slice(row * chromaWidth, chromaWidth);
      var v = cr.Slice(row * chromaWidth, chromaWidth);
      u[0] = (byte)(line[0] & 0xF0);
      y[0] = (byte)((line[0] & 15) << 4);
      v[0] = (byte)(line[1] & 0xF0);
      y[1] = _Add(y[0], deltas[line[1] & 15]);

      for (var x = 2; x < this._width; x += 2) {
        var c = x / 2;
        u[c] = _Add(u[c - 1], deltas[line[x] >> 4]);
        y[x] = _Add(y[x - 1], deltas[line[x] & 15]);
        v[c] = _Add(v[c - 1], deltas[line[x + 1] >> 4]);
        y[x + 1] = _Add(y[x], deltas[line[x + 1] & 15]);
      }
    }

    frame = new() {
      Width = this._width, Height = this._height,
      Format = PixelFormat.Yuv422P8, PixelData = pixels,
    };
    return true;
  }

  private static byte _Add(byte predictor, byte delta) => unchecked((byte)(predictor + (sbyte)delta));
}

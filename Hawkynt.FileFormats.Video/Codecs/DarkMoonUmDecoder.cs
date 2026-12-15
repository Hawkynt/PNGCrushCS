using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes a bank-ordered indexed raster and its frame-local VGA palette.</summary>
public sealed class DarkMoonUmDecoder : IVideoCodecDecoder<DarkMoonUmDecoder> {

  private const int _WIDTH = 256;
  private const int _HEIGHT = 128;
  private const int _PIXELS = _WIDTH * _HEIGHT;
  private const int _BANK = _PIXELS / 4;

  private DarkMoonUmDecoder() { }

  public static string CodecName => "Dark Moon UM";
  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("UM  "));

  public static DarkMoonUmDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream) || stream.Width != _WIDTH || stream.Height != _HEIGHT || stream.BitsPerPixel != 8)
      throw new NotSupportedException("Dark Moon UM requires a 256x128 8-bit indexed raster.");
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.Length != _PIXELS + 768)
      throw new InvalidDataException("Dark Moon UM frame has an incomplete raster or palette.");

    Span<byte> palette = stackalloc byte[768];
    for (var i = 0; i < palette.Length; ++i) {
      var component = data[_PIXELS + i];
      if (component > 63)
        throw new InvalidDataException("Dark Moon UM palette contains a component outside VGA DAC range.");
      palette[i] = ChannelScaling.Expand6(component);
    }

    var rgb = new byte[_PIXELS * 3];
    for (var pixel = 0; pixel < _PIXELS; ++pixel) {
      var index = data[(pixel & 3) * _BANK + (pixel >> 2)];
      palette.Slice(index * 3, 3).CopyTo(rgb.AsSpan(pixel * 3, 3));
    }

    frame = new() { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Rgb24, PixelData = rgb };
    return true;
  }
}

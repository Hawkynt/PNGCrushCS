using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Expands independent LMS Sega CD tile pictures to a grayscale display image.</summary>
public sealed class LmsVideoDecoder : IVideoCodecDecoder<LmsVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LMS ");

  public static string CodecName => "Ecco LMS tiles";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static LmsVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width != 128 || stream.Height != 128)
      throw new NotSupportedException("LMS tiles require a 128x128 LMS video stream.");
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.Length != 8192)
      throw new InvalidDataException("An LMS picture is exactly 8192 bytes.");
    var pixels = new byte[128 * 128];
    var source = packet.Data.Span;
    for (var y = 0; y < 128; ++y)
      for (var x = 0; x < 128; ++x) {
        var tile = (y / 32) * 64 + (x / 8) * 4 + (y % 32) / 8;
        var packed = source[tile * 32 + (y % 8) * 4 + (x % 8) / 2];
        pixels[y * 128 + x] = (byte)(((x & 1) == 0 ? packed >> 4 : packed & 15) * 17);
      }

    frame = new() { Width = 128, Height = 128, Format = PixelFormat.Gray8, PixelData = pixels };
    return true;
  }
}

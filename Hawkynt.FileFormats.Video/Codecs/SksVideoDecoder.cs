using System;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Decodes the independent JPEG pictures in Ascon SKS with reversed chroma planes.</summary>
public sealed class SksVideoDecoder : IVideoCodecDecoder<SksVideoDecoder> {

  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("sks ");

  public static string CodecName => "Ascon SKS";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(_CODEC)
          || (stream.Codec == CodecTag.None && string.Equals(stream.CodecId, "sks", StringComparison.OrdinalIgnoreCase)));
  }

  public static SksVideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("The Ascon SKS decoder requires a native SKS video stream.");
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    // SKS stores chroma in Cr, Cb order; exchange the planes before YCbCr-to-RGB conversion.
    frame = JpegFile.ToRawImage(JpegManagedDecoder.Decode(packet.Data.Span, 1, swapChroma: true));
    return true;
  }
}

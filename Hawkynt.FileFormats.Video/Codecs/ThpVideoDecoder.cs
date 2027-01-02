using System;
using FileFormat.Codecs.Thp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the pictures of Nintendo's THP and MTH films: baseline JPEG without byte stuffing.</summary>
/// <remarks>Every picture stands for itself. Reconstructed sample for sample as FFmpeg's <c>thp</c> decoder does; see <c>SPEC.md</c>.</remarks>
public sealed class ThpVideoDecoder : IVideoCodecDecoder<ThpVideoDecoder> {

  internal const string CodecId = "thp";
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("THP ");

  private ThpVideoDecoder() { }

  public static string CodecName => "Nintendo THP Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec == Tag || string.Equals(stream.CodecId, CodecId, StringComparison.OrdinalIgnoreCase));
  }

  public static ThpVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = packet.Data.IsEmpty ? null! : ThpPicture.Decode(packet.Data.ToArray());
    return frame != null;
  }
}

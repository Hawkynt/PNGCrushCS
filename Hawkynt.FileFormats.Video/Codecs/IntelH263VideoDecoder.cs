using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Intel's pre-standard H.263 picture headers and shared H.263 macroblocks.</summary>
public sealed class IntelH263VideoDecoder : IVideoCodecDecoder<IntelH263VideoDecoder> {

  private readonly H263VideoDecoder _decoder;

  private IntelH263VideoDecoder(MediaStreamInfo stream) => this._decoder = H263VideoDecoder.CreateIntel(stream);

  public static string CodecName => "Intel H.263 (I263)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(IntelH263VideoEncoder.Codec)
        || string.Equals(stream.CodecId, "h263i", StringComparison.OrdinalIgnoreCase));
  }

  public static IntelH263VideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("Expected an I263 video stream.");
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) => this._decoder.TryDecode(packet, out frame);
}

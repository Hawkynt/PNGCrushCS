using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Intel's pre-standard H.263 picture headers and shared H.263 macroblocks.</summary>
public sealed class IntelH263VideoDecoder : IVideoCodecDecoder<IntelH263VideoDecoder> {

  private readonly H263VideoDecoder _decoder;

  private IntelH263VideoDecoder(MediaStreamInfo stream, bool referenceOnly = false) => this._decoder = H263VideoDecoder.CreateIntel(stream, referenceOnly);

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

  internal static IntelH263VideoDecoder CreateReferenceOnly(MediaStreamInfo stream) => new(stream, true);

  public bool TryDecode(CodedPacket packet, out RawImage frame) => this._decoder.TryDecode(packet, out frame);

  /// <summary>Returns a pending P picture if the stream ended without its display packet.</summary>
  public IEnumerable<RawImage> Flush() => this._decoder.Flush();
}

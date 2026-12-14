using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes lossy Intel H.263 I/P pictures using the shared H.263 macroblock writer.</summary>
/// <remarks>FFmpeg decodes the AVI it writes to within one quantisation step of the source.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class IntelH263VideoEncoder : IVideoCodecEncoder<IntelH263VideoEncoder> {

  private readonly H263VideoEncoder _encoder;

  private IntelH263VideoEncoder(MediaStreamInfo stream) => this._encoder = H263VideoEncoder.CreateIntel(stream);

  public static string CodecName => IntelH263VideoDecoder.CodecName;

  public static CodecTag Codec => CodecTag.FromCharacters("I263");

  public static IntelH263VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet)
    => this._encoder.TryEncode(frame, presentationTimestamp, out packet);

  public IEnumerable<CodedPacket> Flush() => this._encoder.Flush();

  public MediaStreamInfo DescribeStream() => this._encoder.DescribeStream();
}

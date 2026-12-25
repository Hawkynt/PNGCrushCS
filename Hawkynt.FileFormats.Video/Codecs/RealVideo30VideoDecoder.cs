using System;
using System.Collections.Generic;
using FileFormat.Codecs.RealVideo34;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes RealVideo 3, named <c>RV30</c> by RealMedia containers.</summary>
/// <remarks>
/// Converted from FFmpeg's LGPL-2.1-or-later RealVideo 3/4 decoder (rv34.c, rv30.c and their DSP and
/// table files); see Codecs/RealVideo34/SPEC.md and THIRD-PARTY-NOTICE.FFmpeg-RV34.txt. Pictures come out as
/// planar 4:2:0 YUV in FFmpeg's order: each reference picture when the next one arrives, B pictures at once,
/// and the last reference from <see cref="Flush"/>.
/// </remarks>
public sealed class RealVideo30VideoDecoder : IVideoCodecDecoder<RealVideo30VideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("RV30");
  private readonly Rv34Decoder _decoder;

  private RealVideo30VideoDecoder(Rv34Decoder decoder) => this._decoder = decoder;

  public static string CodecName => "RealVideo 3 (RV30)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static RealVideo30VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"{stream.Codec} is not RealVideo 3.");

    return new(Rv34DecoderFactory.Create(stream, rv30: true));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    ArgumentNullException.ThrowIfNull(packet);
    var picture = this._decoder.Decode(packet.Data.Span, packet.Fragments);
    frame = picture == null ? null! : Rv34DecoderFactory.ToImage(picture);
    return picture != null;
  }

  public IEnumerable<RawImage> Flush() {
    var picture = this._decoder.Flush();
    return picture == null ? [] : [Rv34DecoderFactory.ToImage(picture)];
  }
}

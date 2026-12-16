using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Auravision AURA: differential YUV 4:1:1 and bottom-up packed UYVY.</summary>
/// <remarks>
/// Shares the Creative YUV packet walk. The 48-byte AURA header places luma differences at offset
/// 16 and both chroma tables at offset 32, as in FFmpeg's cyuv.c (LGPL-2.1-or-later,
/// Mike Melanson). Row seeds and nibble order are otherwise identical.
/// </remarks>
public sealed class AuraVideoDecoder : IVideoCodecDecoder<AuraVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("AURA");
  private readonly CreativeYuvVideoDecoder _decoder;

  private AuraVideoDecoder(CreativeYuvVideoDecoder decoder) => this._decoder = decoder;

  public static string CodecName => "Auravision AURA";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static AuraVideoDecoder Create(MediaStreamInfo stream)
    => new(CreativeYuvVideoDecoder.CreateShared(stream, aura: true));

  /// <summary>Decodes an independent picture; an empty packet supplies no new picture.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.IsEmpty) {
      frame = null!;
      return false;
    }

    return this._decoder.TryDecode(packet, out frame);
  }

  internal byte[][] DecodeCodedPlanes(ReadOnlySpan<byte> data) => this._decoder.DecodeCodedPlanes(data);
}

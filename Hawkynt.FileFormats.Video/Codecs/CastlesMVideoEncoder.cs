using System;
using System.IO;
using FileFormat.CastlesM;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes exact 64-shade Gray8 pictures as independent Castles II M tile frames.</summary>
/// <remarks>
/// This is a fixture encoder, not a general-purpose lossy grayscale encoder. It refuses samples
/// outside the format's 64 representable shades and does not invent timestamps the container cannot store.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class CastlesMVideoEncoder : IVideoCodecEncoder<CastlesMVideoEncoder> {

  private readonly MediaStreamInfo _stream;

  private CastlesMVideoEncoder(MediaStreamInfo requested) => this._stream = new() {
    Index = requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.None,
    CodecId = CastlesMContainer.CodecId,
    Width = requested.Width,
    Height = requested.Height,
    BitsPerPixel = 6,
    ContainerPrivateData = requested.ContainerPrivateData,
  };

  public static string CodecName => CastlesMVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.None;

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && stream.Codec == CodecTag.None
      && string.Equals(stream.CodecId, CastlesMContainer.CodecId, StringComparison.OrdinalIgnoreCase);
  }

  public static CastlesMVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not Castles II M (byon-m).");
    if (stream.Index != 0)
      throw new NotSupportedException("Castles II M has only video stream zero.");
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue
        || (stream.Width & 1) != 0 || (stream.Height & 1) != 0)
      throw new NotSupportedException($"Castles II M fixture encoding needs positive even 16-bit dimensions, not {stream.Width}x{stream.Height}.");
    if (stream.BitsPerPixel is not (0 or 6) || !stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("Castles II M fixture encoding uses six-bit grayscale and no codec-private data.");
    if (stream.ContainerPrivateData.Length is not (0 or 2))
      throw new NotSupportedException("Castles II M preserves exactly two unknown header bytes when they are supplied.");
    if (stream.TimeBase.IsKnown || stream.FrameRate.IsKnown || stream.DeclaredFrameCount != null
        || stream.Language != null || stream.Name != null)
      throw new NotSupportedException("Castles II M has no documented timing, frame count or stream labels.");

    try {
      _ = checked(stream.Width * stream.Height);
    } catch (OverflowException) {
      throw new NotSupportedException("Castles II M picture geometry exceeds the supported pixel buffer size.");
    }

    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (presentationTimestamp != null)
      throw new NotSupportedException("Castles II M has no timestamp fields.");
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException(
        $"Castles II M fixture geometry is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");

    var payload = CastlesMTileCodec.EncodeIntra(frame);
    packet = new(this._stream.Index, payload, IsKeyFrame: true);
    return true;
  }
}

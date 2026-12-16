using System;
using System.IO;
using FileFormat.CastlesM;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes exact 64-shade grayscale pictures as independent Castles II M tile frames.</summary>
/// <remarks>
/// This is a fixture encoder, not a general-purpose lossy grayscale encoder. Input pictures are
/// converted to Gray8 and samples outside the format's 64 representable shades are refused. The
/// container has no timestamp fields, so input presentation timestamps are not carried into packets.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class CastlesMVideoEncoder : IVideoCodecEncoder<CastlesMVideoEncoder> {

  private static readonly CodecTag _Tag = CastlesMContainer.Tag;
  private readonly MediaStreamInfo _stream;

  private CastlesMVideoEncoder(MediaStreamInfo requested) => this._stream = new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = _Tag,
    CodecId = CastlesMContainer.CodecId,
    Width = requested.Width,
    Height = requested.Height,
    BitsPerPixel = 6,
  };

  public static string CodecName => CastlesMVideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec == _Tag
        || string.Equals(stream.CodecId, CastlesMContainer.CodecId, StringComparison.OrdinalIgnoreCase));
  }

  public static CastlesMVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not Castles II M (byon-m).");
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue
        || (stream.Width & 1) != 0 || (stream.Height & 1) != 0)
      throw new NotSupportedException($"Castles II M fixture encoding needs positive even 16-bit dimensions, not {stream.Width}x{stream.Height}.");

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
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException(
        $"Castles II M fixture geometry is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The Castles II M source picture does not contain enough pixel data.");

    var gray = frame.Format == PixelFormat.Gray8 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Gray8);
    var payload = CastlesMTileCodec.EncodeIntra(gray);
    packet = new(this._stream.Index, payload, IsKeyFrame: true);
    return true;
  }
}

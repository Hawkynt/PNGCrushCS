using System;
using System.IO;
using FileFormat.CastlesM;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Castles II's six-bit grayscale 2x2 tile stream, including previous-frame skips.</summary>
/// <remarks>
/// The published description supplies the tile opcodes but not their traversal or sample expansion.
/// This decoder assumes raster-order tiles and standard six-to-eight-bit bit replication; see
/// <c>castles-ii-m-spec.md</c> for the evidence and unverified profile.
/// </remarks>
public sealed class CastlesMVideoDecoder : IVideoCodecDecoder<CastlesMVideoDecoder> {

  private readonly int _streamIndex;
  private readonly int _width;
  private readonly int _height;
  private byte[]? _previous;

  private CastlesMVideoDecoder(int streamIndex, int width, int height) {
    this._streamIndex = streamIndex;
    this._width = width;
    this._height = height;
  }

  public static string CodecName => "Castles II greyscale video (byon-m)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec == CastlesMContainer.Tag
        || string.Equals(stream.CodecId, CastlesMContainer.CodecId, StringComparison.OrdinalIgnoreCase));
  }

  public static CastlesMVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not Castles II M (byon-m).");
    if (stream.Index != 0)
      throw new NotSupportedException("Castles II M has only video stream zero.");
    if (stream.Width <= 0 || stream.Height <= 0 || (stream.Width & 1) != 0 || (stream.Height & 1) != 0)
      throw new NotSupportedException(
        $"Castles II M uses 2x2 tiles, so stream {stream.Index} needs positive even dimensions; it states {stream.Width}x{stream.Height}.");
    if (stream.BitsPerPixel is not (0 or 6))
      throw new NotSupportedException($"Castles II M has six-bit grayscale samples, not {stream.BitsPerPixel}-bit samples.");
    if (!stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("Castles II M has no codec-private data block.");

    try {
      _ = checked(stream.Width * stream.Height);
    } catch (OverflowException) {
      throw new NotSupportedException($"Castles II M picture geometry {stream.Width}x{stream.Height} exceeds the supported pixel buffer size.");
    }

    return new(stream.Index, stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.StreamIndex != this._streamIndex)
      throw new InvalidDataException($"Castles II M decoder for stream {this._streamIndex} received stream {packet.StreamIndex}.");

    var previous = this._previous;
    var pixels = previous is null
      ? CastlesMTileCodec.Decode(packet.Data.Span, this._width, this._height, ReadOnlySpan<byte>.Empty, out _)
      : CastlesMTileCodec.Decode(packet.Data.Span, this._width, this._height, previous, out _);
    this._previous = pixels;

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Gray8,
      PixelData = pixels,
    };
    return true;
  }
}

using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes independent bottom-up AMV JPEG scans using the stream geometry.</summary>
public sealed class AmvVideoDecoder : IVideoCodecDecoder<AmvVideoDecoder> {

  private readonly int _width;
  private readonly int _height;

  private AmvVideoDecoder(MediaStreamInfo stream) {
    AmvJpeg.ValidateGeometry(stream);
    this._width = stream.Width;
    this._height = stream.Height;
  }

  public static string CodecName => "AMV video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video &&
      (stream.Codec.EqualsIgnoringCase(AmvJpeg.Tag) || stream.Codec.EqualsIgnoringCase(AmvJpeg.AviTag) || string.Equals(stream.CodecId, "amv", StringComparison.OrdinalIgnoreCase));
  }

  public static AmvVideoDecoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.IsEmpty) {
      frame = null!;
      return false;
    }

    var data = packet.Data.Span;
    AmvJpeg.ValidatePacket(data, this._width, this._height);
    var cols = (this._width + 15) / 16;
    var rows = (this._height + 15) / 16;
    var planes = new[] { new byte[cols * rows * 256], new byte[cols * rows * 64], new byte[cols * rows * 64] };
    AmvJpeg.DecodeScan(data, cols, rows, planes);
    var cw = (this._width + 1) / 2;
    var ch = (this._height + 1) / 2;
    var y = _VisibleFlipped(planes[0], cols * 16, this._width, this._height);
    var u = _VisibleFlipped(planes[1], cols * 8, cw, ch);
    var v = _VisibleFlipped(planes[2], cols * 8, cw, ch);
    frame = RawImageFactory.FromYuv420P8(this._width, this._height,
      y, this._width, u, v, cw,
      colorInfo: new() {
        Range = RawColorRange.Full, Matrix = RawMatrixCoefficients.Bt601, ChromaLocation = RawChromaLocation.Center,
      });
    return true;
  }

  /// <summary>The visible part of a padded plane, with the stored bottom row first turned top-down.</summary>
  private static byte[] _VisibleFlipped(byte[] plane, int stride, int width, int height) {
    var result = new byte[checked(width * height)];
    for (var y = 0; y < height; ++y)
      plane.AsSpan((height - 1 - y) * stride, width).CopyTo(result.AsSpan(y * width, width));
    return result;
  }
}

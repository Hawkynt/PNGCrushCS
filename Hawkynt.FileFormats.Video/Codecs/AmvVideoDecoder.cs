using System;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Decodes independent bottom-up AMV JPEG scans using the stream geometry.</summary>
public sealed class AmvVideoDecoder : IVideoCodecDecoder<AmvVideoDecoder> {

  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _header;

  private AmvVideoDecoder(MediaStreamInfo stream) {
    AmvJpeg.ValidateGeometry(stream);
    this._width = stream.Width;
    this._height = stream.Height;
    this._header = AmvJpeg.Header(stream.Width, stream.Height);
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
    var jpeg = new byte[checked(this._header.Length + data.Length - 2)];
    this._header.CopyTo(jpeg, 0);
    data[2..].CopyTo(jpeg.AsSpan(this._header.Length));
    var planes = JpegManagedDecoder.DecodeToPlanes(jpeg, upsample: false).Planes;
    var cw = (this._width + 1) / 2;
    var ch = (this._height + 1) / 2;
    _FlipRows(planes[0], this._width, this._height);
    _FlipRows(planes[1], cw, ch);
    _FlipRows(planes[2], cw, ch);
    frame = RawImageFactory.FromYuv420P8(this._width, this._height,
      planes[0], this._width, planes[1], planes[2], cw,
      colorInfo: new() {
        Range = RawColorRange.Full, Matrix = RawMatrixCoefficients.Bt601, ChromaLocation = RawChromaLocation.Center,
      });
    return true;
  }

  private static void _FlipRows(byte[] plane, int width, int height) {
    for (var y = 0; y < height / 2; ++y)
      for (var x = 0; x < width; ++x) {
        var a = y * width + x;
        var b = (height - 1 - y) * width + x;
        (plane[a], plane[b]) = (plane[b], plane[a]);
      }
  }
}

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
    var image = JpegFile.ToRawImage(JpegReader.FromSpan(jpeg));
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Rgb24,
      PixelData = AmvJpeg.FlipRgb(image.ToRgb24(), this._width, this._height),
    };
    return true;
  }
}

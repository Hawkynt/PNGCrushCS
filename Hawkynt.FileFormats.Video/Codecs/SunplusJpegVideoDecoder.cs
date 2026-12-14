using System;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Decodes independent Sunplus JPEG (SP5X) packets using the shared JPEG reader.</summary>
public sealed class SunplusJpegVideoDecoder : IVideoCodecDecoder<SunplusJpegVideoDecoder> {
  private static readonly CodecTag _SP54 = CodecTag.FromCharacters("SP54");
  private static readonly CodecTag _SP5X = CodecTag.FromCharacters("SP5X");
  private readonly int _width;
  private readonly int _height;

  private SunplusJpegVideoDecoder(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    SunplusJpegScan.ValidateGeometry(stream.Width, stream.Height);
    this._width = stream.Width;
    this._height = stream.Height;
  }

  public static string CodecName => "Sunplus JPEG (SP5X)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video &&
           (stream.Codec.EqualsIgnoringCase(_SP54) || stream.Codec.EqualsIgnoringCase(_SP5X) ||
            string.Equals(stream.CodecId, "sp5x", StringComparison.OrdinalIgnoreCase));
  }

  public static SunplusJpegVideoDecoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.IsEmpty) {
      frame = null!;
      return false;
    }
    var decoded = JpegManagedDecoder.DecodeToPlanes(SunplusJpegScan.ToJpeg(packet.Data.Span, this._width, this._height), upsample: false);
    var planes = decoded.Planes;
    var pixels = new byte[checked(planes[0].Length + planes[1].Length + planes[2].Length)];
    planes[0].CopyTo(pixels, 0);
    planes[1].CopyTo(pixels, planes[0].Length);
    planes[2].CopyTo(pixels, planes[0].Length + planes[1].Length);
    frame = new() {
      Width = decoded.Width, Height = decoded.Height, Format = PixelFormat.Yuv420P8, PixelData = pixels,
      ColorInfo = new RawImageColorInfo {
        Range = RawColorRange.Full, Matrix = RawMatrixCoefficients.Bt601, ChromaLocation = RawChromaLocation.Center,
      },
    };
    return true;
  }
}

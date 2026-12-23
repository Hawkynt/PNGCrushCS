using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes CD-i Delta YUV (DYUV), the Green Book's DPCM coding of natural images.</summary>
/// <remarks>
/// The encoding model of the Green Book, chapter V, section 3.4.1: the picture is brought to 4:2:2
/// Y, U, V (CCIR 601 levels; a <see cref="PixelFormat.Yuv422P8"/> source is taken as it is), and each
/// component of each line is coded from the line's start value onwards by choosing, for every sample,
/// the difference of figure V.16 that lands closest to it from the value decoded so far — so errors
/// never accumulate. As section 3.4.1.3 requires, a difference whose true sum would leave 0..255 and
/// wrap around is never chosen. Every line starts from black (Y 16, U and V 128), the start values
/// every decoder assumes when none are stated; the stream's codec private data says so explicitly.
/// </remarks>
public sealed class DyuvVideoEncoder : IVideoCodecEncoder<DyuvVideoEncoder> {

  private static readonly byte[] _Start = [16, 128, 128];

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;

  private DyuvVideoEncoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = DyuvVideoDecoder.Tag,
      Handler = DyuvVideoDecoder.Tag,
      CodecId = "dyuv",
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 8,
      CodecPrivateData = _Start,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "CD-i Delta YUV (DYUV)";

  public static CodecTag Codec => DyuvVideoDecoder.Tag;

  public static DyuvVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("DYUV can only encode a video stream.");

    DyuvVideoDecoder.ValidateGeometry(stream.Width, stream.Height);
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException($"DYUV geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    var half = this._width / 2;
    var planes = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv422P8, half, this._height);
    var luma = planes.AsSpan(0, this._width * this._height);
    var cb = planes.AsSpan(this._width * this._height, half * this._height);
    var cr = planes.AsSpan(this._width * this._height + half * this._height, half * this._height);

    var data = new byte[this._width * this._height];
    for (var y = 0; y < this._height; ++y) {
      int yv = _Start[0], uv = _Start[1], vv = _Start[2];
      for (var x = 0; x < half; ++x) {
        var u = Code(ref uv, cb[y * half + x]);
        var y0 = Code(ref yv, luma[y * this._width + x * 2]);
        var v = Code(ref vv, cr[y * half + x]);
        var y1 = Code(ref yv, luma[y * this._width + x * 2 + 1]);
        data[y * this._width + x * 2] = (byte)((u << 4) | y0);
        data[y * this._width + x * 2 + 1] = (byte)((v << 4) | y1);
      }
    }

    packet = new(this._stream.Index, data, presentationTimestamp, presentationTimestamp, 1, IsKeyFrame: true);
    return true;
  }

  /// <summary>The code whose difference brings <paramref name="value"/> closest to <paramref name="target"/>
  /// without wrapping past 0 or 255; <paramref name="value"/> becomes the decoded result.</summary>
  internal static int Code(ref int value, int target) {
    var best = 0;
    var bestError = int.MaxValue;
    for (var code = 0; code < 16; ++code) {
      var difference = DyuvVideoDecoder.Differences[code];
      // Code 8 is plus or minus 128 alike under modulo arithmetic; only one of the two stays in range.
      var signed = code == 8 ? (value >= 128 ? -128 : 128) : difference < 128 ? difference : difference - 256;
      var result = value + signed;
      if (result is < 0 or > 255)
        continue;
      var error = Math.Abs(result - target);
      if (error < bestError) {
        bestError = error;
        best = code;
      }
    }

    value = (value + DyuvVideoDecoder.Differences[best]) & 0xFF;
    return best;
  }
}

using System;
using System.IO;
using FileFormat.Codecs.Aslc;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes the Alparysoft Lossless Codec (<c>ASLC</c>): three median-predicted planes, each coded raw,
/// with LZW or with a static Huffman code. See <c>Codecs/Aslc/SPEC.md</c>.
/// </summary>
/// <remarks>
/// The specification was written from static analysis of the vendor's VfW driver and from the vendor
/// encoder run as a black box; both corpus files decode and agree with each other. RGB24 and RGB32
/// sources decode to top-down <see cref="PixelFormat.Bgr24"/> (RGB32 alpha is not coded), YUY2 to
/// <see cref="PixelFormat.Yuv422P8"/> and YV12 to <see cref="PixelFormat.Yuv420P8"/>.
/// <para/>
/// <b>Vendor quirks reproduced.</b> The vendor Huffman encoder drops the high-order bytes of each
/// plane's last partial code word, so the last few samples of such a plane read whatever follows;
/// this decoder reads exactly what the vendor decoder reads. A record yielding fewer samples than
/// its plane leaves the previous plane's residuals in place, as the vendor's shared buffer does.
/// </remarks>
public sealed class AslcVideoDecoder : IVideoCodecDecoder<AslcVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("ASLC");

  private readonly AslcFormat _format;
  private readonly int _width;
  private readonly int _height;
  private readonly int _streamIndex;
  private readonly byte[] _residuals;

  private AslcVideoDecoder(AslcFormat format, int width, int height, int streamIndex) {
    this._format = format;
    this._width = width;
    this._height = height;
    this._streamIndex = streamIndex;
    this._residuals = new byte[width * height];
  }

  public static string CodecName => "Alparysoft Lossless";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static AslcVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("ASLC can only decode a video stream.");
    var height = Math.Abs(stream.Height);
    AslcFormat.RequireGeometry(stream.Width, height, stream.Index);
    var format = AslcFormat.Parse(stream.CodecPrivateData.Span, stream.Index);
    return new(format, stream.Width, height, stream.Index);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    var planes = this._format.Planes(this._width, this._height);
    var decoded = new byte[planes.Length][];
    var position = 0;
    for (var p = 0; p < planes.Length; ++p) {
      var (w, h) = planes[p];
      var count = w * h;
      var residuals = this._residuals.AsSpan(0, count);
      var remaining = data[Math.Min(position, data.Length)..];
      if (!this._format.EntropyCoded) {
        if (remaining.Length < count)
          throw new InvalidDataException($"Video stream {this._streamIndex} carries a truncated raw ASLC plane.");
        remaining[..count].CopyTo(residuals);
        position += count;
      } else if (this._format.Coder == AslcFormat.CODER_HUFFMAN)
        position += AslcHuffman.Decode(remaining, residuals);
      else
        position += AslcLzw.Decode(remaining, residuals, this._format.CoderParameter);

      var plane = new byte[count];
      if (this._format.Prediction)
        AslcPlanes.Reconstruct(residuals, plane, w, h);
      else
        residuals.CopyTo(plane);
      decoded[p] = plane;
    }
    if (position > data.Length)
      throw new InvalidDataException($"Video stream {this._streamIndex} carries an ASLC packet shorter than its plane records.");

    frame = this._format.Source switch {
      AslcSource.Yuy2 => RawImageFactory.FromYuv422P8(this._width, this._height, decoded[0], this._width, decoded[1], decoded[2], this._width / 2),
      AslcSource.Yv12 => RawImageFactory.FromYuv420P8(this._width, this._height, decoded[0], this._width, decoded[2], decoded[1], this._width / 2),
      _ => this._Rgb(decoded),
    };
    return true;
  }

  private RawImage _Rgb(byte[][] planes) {
    // Plane roles in coding order: RGB24 G, B, R; RGB32 B, G, R. Decorrelated B and R are coded as differences from G.
    var (b, g, r) = this._format.Source == AslcSource.Rgb32 ? (planes[0], planes[1], planes[2]) : (planes[1], planes[0], planes[2]);
    var add = this._format.Decorrelate;
    var width = this._width;
    var height = this._height;
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y) {
      // Planes hold bottom-up rows; interlace correction stores even rows in the second half.
      var row = this._format.Interlace ? ((y & 1) == 0 ? height / 2 + y / 2 : y / 2) : y;
      var target = (height - 1 - y) * width * 3;
      var source = row * width;
      for (var x = 0; x < width; ++x) {
        var green = g[source + x];
        pixels[target + x * 3] = add ? (byte)(b[source + x] + green) : b[source + x];
        pixels[target + x * 3 + 1] = green;
        pixels[target + x * 3 + 2] = add ? (byte)(r[source + x] + green) : r[source + x];
      }
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
  }
}

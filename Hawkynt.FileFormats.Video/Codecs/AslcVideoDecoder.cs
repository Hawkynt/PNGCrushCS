using System;
using System.IO;
using FileFormat.Codecs.Aslc;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes the Alparysoft Lossless Codec (<c>ASLC</c>): three median-predicted planes (one for the greyscale
/// source), each coded raw, with LZW or with a static Huffman code. See <c>Codecs/Aslc/SPEC.md</c>.
/// </summary>
/// <remarks>
/// The specification was written from static analysis of the vendor's VfW driver and checked with the vendor
/// encoder and decoder run as black boxes. RGB24 and RGB32 sources decode to top-down
/// <see cref="PixelFormat.Bgr24"/> (RGB32 alpha is not coded), RGB8 to <see cref="PixelFormat.Gray8"/>, the
/// 4:2:2 sources (YUY2, UYVY, YVYU) to <see cref="PixelFormat.Yuv422P8"/> and the 4:2:0 sources (YV12, I420)
/// to <see cref="PixelFormat.Yuv420P8"/>.
/// <para/>
/// <b>Vendor quirks reproduced.</b> The vendor Huffman encoder drops the high-order bytes of each
/// plane's last partial code word, so the last few samples of such a plane read whatever follows;
/// this decoder reads them as the vendor decoder does, with zero past the packet. A record yielding fewer
/// samples than its plane leaves the previous plane's residuals in place. Without prediction every plane
/// comes out one row high with a zero last row, and UYVY chroma lands in swapped positions, both exactly
/// as the vendor decoder outputs them.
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
        // Without prediction the vendor decoder copies each plane one row up and leaves its last row zero.
        residuals[w..].CopyTo(plane);
      decoded[p] = plane;
    }
    if (position > data.Length)
      throw new InvalidDataException($"Video stream {this._streamIndex} carries an ASLC packet shorter than its plane records.");

    frame = this._format.Source switch {
      AslcSource.Grey => this._Grey(decoded[0]),
      AslcSource.Yuy2 or AslcSource.Uyvy or AslcSource.Yvyu => this._Yuv(decoded, PixelFormat.Yuv422P8, this._height),
      AslcSource.Yv12 or AslcSource.I420 => this._Yuv(decoded, PixelFormat.Yuv420P8, this._height / 2),
      _ => this._Rgb(decoded),
    };
    return true;
  }

  // YUV planes are top-down; the second coded plane is V for YVYU and YV12.
  private RawImage _Yuv(byte[][] planes, PixelFormat format, int chromaHeight) {
    var width = this._width;
    var height = this._height;
    var y = this._Deinterlace(planes[0], width, height, 0);
    var first = this._Deinterlace(planes[1], width / 2, chromaHeight, 1);
    var second = this._Deinterlace(planes[2], width / 2, chromaHeight, 2);
    var (u, v) = this._format.VFirst ? (second, first) : (first, second);
    return format == PixelFormat.Yuv422P8
      ? RawImageFactory.FromYuv422P8(width, height, y, width, u, v, width / 2)
      : RawImageFactory.FromYuv420P8(width, height, y, width, u, v, width / 2);
  }

  // A greyscale plane holds bottom-up rows, like every RGB source.
  private RawImage _Grey(byte[] plane) {
    var width = this._width;
    var height = this._height;
    var pixels = new byte[width * height];
    for (var y = 0; y < height; ++y)
      plane.AsSpan(this._format.PlaneRow(y, height, 0) * width, width).CopyTo(pixels.AsSpan((height - 1 - y) * width));
    return new() { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = pixels };
  }

  private byte[] _Deinterlace(byte[] plane, int width, int height, int index) {
    if (!this._format.Interlace)
      return plane;
    var rows = new byte[plane.Length];
    for (var y = 0; y < height; ++y)
      plane.AsSpan(this._format.PlaneRow(y, height, index) * width, width).CopyTo(rows.AsSpan(y * width));
    return rows;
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
      var row = this._format.PlaneRow(y, height, 0);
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

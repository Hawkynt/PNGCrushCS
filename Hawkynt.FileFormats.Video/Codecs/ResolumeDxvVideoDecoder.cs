using System;
using FileFormat.Codecs.ResolumeDxv;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Resolume DXV (<c>DXDI</c> for DXV 2, <c>DXD3</c> for DXV 3), the VJ codec whose frames are GPU
/// textures: DXT1, DXT5 with premultiplied alpha, and the high-quality YCoCg forms YCG6 and YG10 (with
/// alpha), under DXV's own back-reference coding, LZF or none.
/// </summary>
/// <remarks>
/// Adapted from FFmpeg's <c>libavcodec/dxv.c</c> and <c>texturedsp.c</c>; see
/// <c>ResolumeDxv/THIRD-PARTY-NOTICE.FFmpeg.txt</c> and <c>ResolumeDxv/SPEC.md</c>. Not to be confused with
/// Celestial Impact's unrelated <c>.dxv</c> container. DXT1 comes out as <see cref="PixelFormat.Rgba32"/>
/// with an opaque alpha, DXT5 as straight-alpha <see cref="PixelFormat.Rgba32"/> as FFmpeg un-premultiplies
/// it. The high-quality forms are YCoCg 4:2:0 planes, which no pixel format here names; they are converted
/// to <see cref="PixelFormat.Rgb24"/> (YCG6) or <see cref="PixelFormat.Rgba32"/> (YG10) with the lossless
/// YCoCg matrix, Co and Cg centred on 128, each chroma sample covering its 2x2 luma block, and their coded
/// planes stay available to this package's own tests.
/// </remarks>
public sealed class ResolumeDxvVideoDecoder : IVideoCodecDecoder<ResolumeDxvVideoDecoder> {

  internal static readonly CodecTag Dxv3Tag = CodecTag.FromCharacters("DXD3");
  internal static readonly CodecTag Dxv2Tag = CodecTag.FromCharacters("DXDI");

  private readonly DxvDecoder _decoder;
  private readonly int _width;
  private readonly int _height;

  private ResolumeDxvVideoDecoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._decoder = new(stream.Width, stream.Height);
  }

  /// <summary>
  /// The largest picture area accepted: sixteen megasamples. Run operations let a small packet fill a
  /// texture of any size, so a larger one is taken for damage.
  /// </summary>
  internal const long MaximumArea = 4096L * 4096;

  public static string CodecName => "Resolume DXV";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && (stream.Codec == Dxv3Tag || stream.Codec == Dxv2Tag);
  }

  public static ResolumeDxvVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not Resolume DXV.");
    if (stream.Width <= 0 || stream.Height < 5 || stream.Width > 16384 || stream.Height > 16384
        || (long)stream.Width * stream.Height > MaximumArea)
      throw new NotSupportedException($"Resolume DXV stream {stream.Index} states an unusable picture size {stream.Width}x{stream.Height}; DXV needs at least eight coded rows.");
    return new(stream);
  }

  /// <summary>The texture the last picture carried.</summary>
  internal DxvTexture? LastTexture => this._decoder.LastTexture;

  /// <summary>The last high-quality picture's coded planes, cropped: Y, Cg, Co 4:2:0 and, for YG10, alpha.</summary>
  internal (RawImage Yuv, byte[]? Alpha)? LastPlanes { get; private set; }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var picture = this._decoder.Decode(packet.Data.ToArray());
    int width = this._width, height = this._height;
    if (picture.Rgba != null) {
      var rgba = new byte[width * height * 4];
      for (var y = 0; y < height; ++y)
        picture.Rgba.AsSpan(y * picture.CodedWidth * 4, width * 4).CopyTo(rgba.AsSpan(y * width * 4));
      this.LastPlanes = null;
      frame = new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
      return true;
    }

    // FFmpeg hands these out as YUV 4:2:0 with U the Cg plane and V the Co plane.
    var chromaWidth = (width + 1) / 2;
    var chromaHeight = (height + 1) / 2;
    var area = width * height;
    var chromaArea = chromaWidth * chromaHeight;
    var planes = new byte[area + 2 * chromaArea];
    for (var y = 0; y < height; ++y)
      picture.Y!.AsSpan(y * picture.CodedWidth, width).CopyTo(planes.AsSpan(y * width));
    var chromaStride = picture.CodedWidth / 2;
    var chromaRows = picture.CodedHeight / 2;
    for (var y = 0; y < Math.Min(chromaHeight, chromaRows); ++y) {
      picture.Cg!.AsSpan(y * chromaStride, chromaWidth).CopyTo(planes.AsSpan(area + y * chromaWidth));
      picture.Co!.AsSpan(y * chromaStride, chromaWidth).CopyTo(planes.AsSpan(area + chromaArea + y * chromaWidth));
    }
    byte[]? alpha = null;
    if (picture.Alpha != null) {
      alpha = new byte[area];
      for (var y = 0; y < height; ++y)
        picture.Alpha.AsSpan(y * picture.CodedWidth, width).CopyTo(alpha.AsSpan(y * width));
    }
    this.LastPlanes = (new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = planes }, alpha);

    var channels = alpha != null ? 4 : 3;
    var pixels = new byte[area * channels];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var chroma = (y / 2) * chromaWidth + x / 2;
        int luma = planes[y * width + x];
        var cg = planes[area + chroma] - 128;
        var co = planes[area + chromaArea + chroma] - 128;
        var at = (y * width + x) * channels;
        pixels[at] = (byte)Math.Clamp(luma + co - cg, 0, 255);
        pixels[at + 1] = (byte)Math.Clamp(luma + cg, 0, 255);
        pixels[at + 2] = (byte)Math.Clamp(luma - co - cg, 0, 255);
        if (alpha != null)
          pixels[at + 3] = alpha[y * width + x];
      }
    frame = new() { Width = width, Height = height, Format = alpha != null ? PixelFormat.Rgba32 : PixelFormat.Rgb24, PixelData = pixels };
    return true;
  }
}

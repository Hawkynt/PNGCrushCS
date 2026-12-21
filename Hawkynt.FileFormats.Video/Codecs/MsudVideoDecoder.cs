using System;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Codecs.Msud;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes the MSU Lossless Video Codec (<c>MSUD</c>, 0.6.0 bitstream) in its 4:2:0 modes, 12 and
/// the interlaced 13: key frames coded as LOCO-I median residuals and predicted frames coded as
/// half-sample block motion from one of two earlier pictures plus residuals, every residual under an
/// adaptive binary range coder with neighbour contexts.
/// </summary>
/// <remarks>
/// Written from <c>Codecs/Msud.md</c>, a specification recovered by static analysis of the vendor's
/// <c>MSUlvc06.dll</c> (rung 2: no code taken, its quantiser tables copied as constants). The coding
/// mode is the byte after the 40-byte <c>BITMAPINFOHEADER</c>; whether a picture is intra comes from
/// the container's key-frame flag, as it does for the vendor's decoder. Hands out
/// <see cref="PixelFormat.Yuv420P8"/> — the coded samples, not the vendor's RGB rendering of them.
/// Every picture of the public <c>msud.avi</c> matches the vendor DLL's YV12 output byte for byte.
/// <para/>
/// Refused by name: key frames coded with the older model 1, the YUY2, UYVY and RGB modes (1, 2,
/// 5-10), odd sizes, predicted frames at sizes not a multiple of 8, and vectors that would read
/// outside the 48-sample edge the vendor extends its references by.
/// </remarks>
public sealed class MsudVideoDecoder : IVideoCodecDecoder<MsudVideoDecoder> {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("MSUD");

  internal const byte ProgressiveMode = 12;
  internal const byte InterlacedMode = 13;

  /// <summary>The largest picture accepted, so a forged header cannot ask for gigabytes of planes.</summary>
  internal const int MaxPixels = 16_777_216;

  private readonly int _width;
  private readonly int _height;
  private readonly MsudPictureCoder _coder;

  private MsudVideoDecoder(int width, int height, byte mode) {
    this._width = width;
    this._height = height;
    this._coder = mode == InterlacedMode ? new(width * 2, height / 2) : new(width, height);
  }

  public static string CodecName => "MSU Lossless Video Codec (MSUD)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(Tag);
  }

  public static MsudVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not MSU Lossless Video.");

    var mode = ModeOf(stream)
      ?? throw new NotSupportedException(
        $"Stream {stream.Index} carries no MSUD coding mode: it is the byte after the BITMAPINFOHEADER, and this description has none.");
    if (mode is not (ProgressiveMode or InterlacedMode))
      throw new NotSupportedException(
        $"Stream {stream.Index} is MSUD coding mode {mode}; only the 4:2:0 modes 12 and 13 are implemented (the YUY2, UYVY and RGB modes are not).");

    RequireSize(stream.Width, stream.Height, mode, stream.Index);
    return new(stream.Width, stream.Height, mode);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.Length == 0) {
      frame = null!;
      return false;
    }

    var planes = this._coder.Decode(packet.Data.Span, packet.IsKeyFrame);
    var pixels = new byte[planes[0].Length + planes[1].Length * 2];
    planes[0].CopyTo(pixels, 0);
    planes[2].CopyTo(pixels, planes[0].Length);
    planes[1].CopyTo(pixels, planes[0].Length + planes[1].Length);
    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
    return true;
  }

  /// <summary>The coding mode a description states, or null when it carries no header to state one.</summary>
  internal static byte? ModeOf(MediaStreamInfo stream) {
    var data = stream.CodecPrivateData.Span;
    return data.Length > BitmapInfoHeader.StructSize ? data[BitmapInfoHeader.StructSize] : null;
  }

  internal static void RequireSize(int width, int height, byte mode, int index) {
    if (width < 4 || height < 2 || (long)width * height > MaxPixels)
      throw new NotSupportedException(
        $"Stream {index} states {width}x{height}; MSUD is read here from 4x2 up to {MaxPixels} pixels.");
    if ((width | height) % 2 != 0)
      throw new NotSupportedException(
        $"Stream {index} is {width}x{height}; MSUD's 4:2:0 planes need an even width and height.");
    if (mode == InterlacedMode && height % 4 != 0)
      throw new NotSupportedException(
        $"Stream {index} is interlaced MSUD at a height of {height}; each field's chroma needs a height that is a multiple of 4.");
  }
}

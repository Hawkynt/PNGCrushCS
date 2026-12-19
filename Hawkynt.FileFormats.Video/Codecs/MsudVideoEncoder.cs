using System;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Codecs.Msud;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes the MSU Lossless Video Codec (<c>MSUD</c>) in its 4:2:0 mode 12, or the interlaced
/// mode 13 when the requested description says so: a key frame every 30th picture, predicted frames
/// between them with one vector a macroblock found by a whole-sample search and a half-sample phase.
/// </summary>
/// <remarks>
/// The mirror of <see cref="MsudVideoDecoder"/>, written from <c>Codecs/Msud.md</c>. The header is the
/// vendor's: a 44-byte <c>BITMAPINFOHEADER</c> at 24 bits whose last byte-quad starts with the mode.
/// Lossless for <see cref="PixelFormat.Yuv420P8"/> input; anything else is first brought to 4:2:0,
/// as the vendor's own encoder does in this mode. The vendor's <c>MSUlvc06.dll</c>, run under Wine,
/// decodes what is written here back to the input planes exactly. Mode 13 is chosen by a request
/// whose codec private data is an MSUD header naming mode 13; any other request gets mode 12.
/// Predicted frames need a width and height that are multiples of 8; at other (even) sizes every
/// picture is a key frame.
/// </remarks>
[VerifiedBy(ConformanceOracle.VendorCodec)]
public sealed class MsudVideoEncoder : IVideoCodecEncoder<MsudVideoEncoder> {

  private const int _KEY_FRAME_INTERVAL = 30;
  private const int _SEARCH_RANGE = 8;

  private readonly MediaStreamInfo _stream;
  private readonly MsudPictureCoder _coder;
  private readonly int _chromaWidth;
  private readonly int _chromaHeight;
  private int _sinceKeyFrame;

  private MsudVideoEncoder(MediaStreamInfo stream, byte mode) {
    this._chromaWidth = stream.Width / 2;
    this._chromaHeight = stream.Height / 2;
    this._coder = mode == MsudVideoDecoder.InterlacedMode ? new(stream.Width * 2, stream.Height / 2) : new(stream.Width, stream.Height);

    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize + 4,
      Width: stream.Width,
      Height: stream.Height,
      Planes: 1,
      BitsPerPixel: 24,
      Compression: unchecked((int)MsudVideoDecoder.Tag.Value),
      ImageSize: stream.Width * stream.Height * 3,
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize + 4];
    header.WriteTo(format);
    format[BitmapInfoHeader.StructSize] = mode;

    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = MsudVideoDecoder.Tag,
      Handler = MsudVideoDecoder.Tag,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 24,
      CodecPrivateData = format,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => MsudVideoDecoder.CodecName;

  public static CodecTag Codec => MsudVideoDecoder.Tag;

  public static bool Accepts(MediaStreamInfo stream) => stream.Codec.EqualsIgnoringCase(MsudVideoDecoder.Tag);

  public static MsudVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("MSU Lossless Video can only encode a video stream.");

    var mode = MsudVideoDecoder.ModeOf(stream) == MsudVideoDecoder.InterlacedMode ? MsudVideoDecoder.InterlacedMode : MsudVideoDecoder.ProgressiveMode;
    MsudVideoDecoder.RequireSize(stream.Width, stream.Height, mode, stream.Index);
    return new(stream, mode);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException(
        $"This MSUD stream is {this._stream.Width}x{this._stream.Height}; a picture of {frame.Width}x{frame.Height} arrived.");

    var planes = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv420P8, this._chromaWidth, this._chromaHeight);
    var lumaSize = frame.Width * frame.Height;
    var chromaSize = this._chromaWidth * this._chromaHeight;
    var luma = planes.AsSpan(0, lumaSize).ToArray();
    var cb = planes.AsSpan(lumaSize, chromaSize).ToArray();
    var cr = planes.AsSpan(lumaSize + chromaSize, chromaSize).ToArray();

    var key = this._sinceKeyFrame == 0 || !this._coder.CanPredictNext;
    var data = this._coder.Encode([luma, cr, cb], key, _SEARCH_RANGE);
    this._sinceKeyFrame = key ? 1 : (this._sinceKeyFrame + 1) % _KEY_FRAME_INTERVAL;

    packet = new(
      this._stream.Index,
      data,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: key);
    return true;
  }
}

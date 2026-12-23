using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes FastCodec 1.0 (FourCC <c>FCKK</c>) in its lossless modes, every frame a key frame.
/// </summary>
/// <remarks>
/// Rung 2: written from <c>fastcodec-codec-spec.md</c> (derived from the vendor's <c>fastcodec.dll</c>
/// 1.0 beta). A stream asking for 16 bits per pixel is coded in mode 1 from
/// <see cref="PixelFormat.Yuv422P8"/> pictures, recorded as YUY2 input; any other layout would need a
/// colour conversion and is refused. Every other request is coded in mode 0, lossless RGB, at 32 bits
/// per pixel when asked for and 24 otherwise; eight-bit colour of any layout is accepted, and anything
/// that would change a sample value is refused. The vendor's lossy RGB setting is not written: it
/// converts RGB to YUV 4:2:2 before coding, so it can only add loss to what mode 0 keeps exactly.
/// <para/>
/// Mode 0 needs a width and height that are multiples of four; mode 1 a width that is a multiple of
/// eight and a height that is a multiple of four. The codec has no padding, so other sizes are refused,
/// as the vendor refuses them. The format bytes carry the vendor's default frequency tables, and each
/// packet ends in the four bytes the vendor counts into its length without writing, here zero.
/// <para/>
/// <b>Checked against the vendor DLL run under Wine</b>, which is not an oracle CI can run, hence no
/// <see cref="VerifiedByAttribute"/> claim: packets byte-identical to the vendor's apart from those
/// four trailing bytes, for RGB24, RGB32 and YUV 4:2:2 pictures, and identical stream headers (the
/// SHA-256 of each vendor packet and header is pinned in the tests).
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class FastCodecVideoEncoder : IVideoCodecEncoder<FastCodecVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("FCKK");

  private readonly FastCodecFrameCoder _coder;
  private readonly MediaStreamInfo _stream;
  private readonly bool _yuv;

  private FastCodecVideoEncoder(MediaStreamInfo requested, FastCodecFrameCoder coder, FastCodecStreamHeader header, int bitsPerPixel) {
    this._coder = coder;
    this._yuv = header.Mode == FastCodecStreamHeader.MODE_YUV422;
    this._stream = new() {
      Index = requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = requested.TimeBase,
      FrameRate = requested.FrameRate,
      DeclaredFrameCount = requested.DeclaredFrameCount,
      Width = requested.Width,
      Height = requested.Height,
      BitsPerPixel = bitsPerPixel,
      CodecPrivateData = header.ToFormat(requested.Width, requested.Height, bitsPerPixel, _Tag),
      Language = requested.Language,
      Name = requested.Name,
    };
  }

  public static string CodecName => "FastCodec";

  public static CodecTag Codec => _Tag;

  public static FastCodecVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException($"{CodecName} can only encode a video stream.");

    var bitsPerPixel = stream.BitsPerPixel switch { 16 => 16, 32 => 32, _ => 24 };
    var header = bitsPerPixel == 16
      ? new FastCodecStreamHeader(FastCodecStreamHeader.MODE_YUV422, FastCodecStreamHeader.Yuy2, 16, FastCodecStreamHeader.DefaultTables)
      : new FastCodecStreamHeader(FastCodecStreamHeader.MODE_LOSSLESS_RGB, 0, bitsPerPixel, FastCodecStreamHeader.DefaultTables);
    var coder = FastCodecFrameCoder.For(stream.Width, stream.Height, header.Mode, rgbOutput: false, header.Tables, CodecName);
    return new(stream, coder, header, bitsPerPixel);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    byte[] data;
    if (this._yuv) {
      ArgumentNullException.ThrowIfNull(frame);
      if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
        throw new InvalidDataException(
          $"{CodecName} geometry is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");
      if (frame.Format != PixelFormat.Yuv422P8)
        throw new NotSupportedException(
          $"A 16-bit {CodecName} stream codes YUV 4:2:2 samples and needs {PixelFormat.Yuv422P8} input; {frame.Format} would need "
          + "a colour conversion, so it is refused rather than changed before a lossless coding.");
      if (!frame.HasEnoughPixelData)
        throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared format and dimensions.");

      data = this._coder.EncodeYuv(frame);
    } else
      data = this._coder.EncodeRgb(
        LosslessEncoderInput.Prepare(frame, PixelFormat.Rgb24, this._stream.Width, this._stream.Height, CodecName));

    packet = new(
      this._stream.Index,
      data,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}

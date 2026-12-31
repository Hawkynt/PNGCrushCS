using System;
using System.IO;
using FileFormat.Codecs.Jpeg2000;
using FileFormat.Core;
using FileFormat.Mj2;

namespace FileFormat.Codecs;

/// <summary>The choices a JPEG 2000 film is written with.</summary>
/// <param name="FieldCoded">Whether each picture is coded as two fields, the one with the top row first.</param>
/// <param name="DecompositionLevels">Wavelet levels, 0 to 32; fewer where the smallest component is too small for them.</param>
public sealed record Jpeg2000EncoderSettings(bool FieldCoded = false, int DecompositionLevels = 5);

/// <summary>Encodes lossless JPEG 2000 pictures (reversible 5/3 wavelet) for Motion JPEG 2000 and other containers.</summary>
/// <remarks>
/// Grey, RGB and planar YCbCr are coded at their own depth and sub-sampling, with opacity where the picture has it;
/// RGB takes the reversible colour transform. Indexed pictures are written as RGB. A packet is a whole JP2 file, as
/// FFmpeg's encoder makes it, so that its colour space travels in containers without a place for it; the Motion
/// JPEG 2000 writer moves the header into the sample entry and stores the codestreams alone.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Jpeg2000VideoEncoder : IVideoCodecEncoder<Jpeg2000VideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly Jpeg2000EncoderSettings _settings;

  private Jpeg2000VideoEncoder(MediaStreamInfo stream, Jpeg2000EncoderSettings settings) {
    this._settings = settings;
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec, CodecId = "jpeg2000",
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 24,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => Jpeg2000VideoDecoder.CodecName;
  public static CodecTag Codec { get; } = CodecTag.FromCharacters("mjp2");

  /// <summary>Builds an encoder; a stream whose <c>mjp2</c> sample entry states two fields is field-coded again.</summary>
  public static Jpeg2000VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return Create(stream, new(FieldCoded: Mj2Container.ReadJp2Header(stream.CodecPrivateData.Span) is { FieldCount: 2 }));
  }

  /// <summary>Builds an encoder with the settings given.</summary>
  public static Jpeg2000VideoEncoder Create(MediaStreamInfo stream, Jpeg2000EncoderSettings settings) {
    ArgumentNullException.ThrowIfNull(stream);
    ArgumentNullException.ThrowIfNull(settings);
    if (stream.Kind != MediaStreamKind.Video || stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue)
      throw new NotSupportedException($"JPEG 2000 video needs a picture size of 1 to 65535; {stream.Width}x{stream.Height} was supplied.");

    return new(stream, settings);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException($"This JPEG 2000 stream is {this._stream.Width}x{this._stream.Height}; a picture of {frame.Width}x{frame.Height} arrived.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The picture has fewer bytes than its format and size need.");

    var picture = Jpeg2000PictureWriter.FromRawImage(frame);
    var data = this._settings.FieldCoded
      ? Jpeg2000PictureWriter.ToJp2(picture, frame.Height / 2, this._Code(picture, 0), this._Code(picture, 1))
      : Jpeg2000PictureWriter.ToJp2(picture, frame.Height, picture.Planes.ToCodestream(this._settings.DecompositionLevels, picture.IsRgb));
    packet = new(this._stream.Index, data, presentationTimestamp, presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }

  private byte[] _Code(Jpeg2000PictureWriter.Picture picture, int field)
    => Jpeg2000PictureWriter.Field(picture.Planes, field).ToCodestream(this._settings.DecompositionLevels, picture.IsRgb);

  public MediaStreamInfo DescribeStream() => this._stream;
}

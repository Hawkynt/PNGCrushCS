using System;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Codecs.Vp5;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes On2 VP5 (VP50), with fixed quantization and reconstructed-reference motion prediction.</summary>
/// <remarks>VP5 cannot represent a crop smaller than a macroblock. Progressive coding, q=20 and a
/// twelve-picture refresh interval are the defaults; field coding is opt-in. FFmpeg decodes its output to the
/// managed decoder's planes exactly.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Vp5VideoEncoder : IVideoCodecEncoder<Vp5VideoEncoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("VP50");
  private readonly MediaStreamInfo _stream;
  private readonly Vp5Encoder _encoder;
  private readonly int _keyFrameInterval;
  private int _untilKey;

  private Vp5VideoEncoder(MediaStreamInfo requested, int quantizer, int keyFrameInterval, bool interlaced) {
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: requested.Width, Height: requested.Height,
      Planes: 1, BitsPerPixel: 24, Compression: unchecked((int)_Tag.Value), ImageSize: 0,
      XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0);
    var privateData = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(privateData);
    this._stream = new() {
      Index = requested.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", TimeBase = requested.TimeBase, FrameRate = requested.FrameRate,
      DeclaredFrameCount = requested.DeclaredFrameCount, Width = requested.Width, Height = requested.Height,
      BitsPerPixel = 24, CodecPrivateData = privateData, Language = requested.Language, Name = requested.Name,
    };
    this._keyFrameInterval = keyFrameInterval;
    this._encoder = new(requested.Width / 16, requested.Height / 16, quantizer, interlaced);
  }

  public static string CodecName => "On2 VP5";
  public static CodecTag Codec => _Tag;

  public static bool Accepts(MediaStreamInfo stream) =>
    stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);

  public static Vp5VideoEncoder Create(MediaStreamInfo stream) => Create(stream, 20);

  /// <summary>Creates an encoder with a fixed quantizer (0–63), refresh interval and optional field coding.</summary>
  public static Vp5VideoEncoder Create(MediaStreamInfo stream, int quantizer, int keyFrameInterval = 12, bool interlaced = false) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("VP5 requires a VP50 video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException("VP5 requires positive picture dimensions.");
    if (stream.Width > 4080 || stream.Height > 4080 || (stream.Width & 15) != 0 || (stream.Height & 15) != 0)
      throw new NotSupportedException("VP5 dimensions must be multiples of 16, at most 4080, because it cannot signal a pixel crop.");
    if ((uint)quantizer > 63)
      throw new ArgumentOutOfRangeException(nameof(quantizer));
    if (keyFrameInterval < 1)
      throw new ArgumentOutOfRangeException(nameof(keyFrameInterval));
    return new(stream, quantizer, keyFrameInterval, interlaced);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("VP5 source picture does not match the stream geometry or has incomplete pixel data.");

    var yuv = frame.Format == PixelFormat.Yuv420P8 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Yuv420P8);
    var source = new Vp5Frame(frame.Width / 16, frame.Height / 16);
    for (var plane = 0; plane < 3; ++plane) {
      var width = source.PlaneWidth(plane);
      var height = source.PlaneHeight(plane);
      var samples = yuv.GetPlaneData(plane);
      var target = source.Plane(plane);
      for (var y = 0; y < height; ++y)
        samples.Slice(y * width, width).CopyTo(target.AsSpan((height - 1 - y) * width, width));
    }
    var keyFrame = this._untilKey == 0;
    var data = this._encoder.Encode(source, keyFrame);
    this._untilKey = keyFrame ? this._keyFrameInterval - 1 : this._untilKey - 1;
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: keyFrame);
    return true;
  }
}

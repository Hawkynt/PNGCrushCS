using System;
using System.Buffers.Binary;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes lossless AGM4 raw intra pictures, without an outer entropy wrapper.</summary>
/// <remarks>Inverts the raw intra predictor in FFmpeg's agm.c; other AGM variants are read-only.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class AgmVideoEncoder : IVideoCodecEncoder<AgmVideoEncoder> {
  public static string CodecName => AgmVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("AGM4");
  private readonly MediaStreamInfo _stream;

  public static AgmVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || !stream.Codec.EqualsIgnoringCase(Codec))
      throw new NotSupportedException("The AGM writer supports AGM4 video only.");
    AgmVideoDecoder._ValidateSize(stream.Width, stream.Height);
    if (stream.BitsPerPixel is not (0 or 24))
      throw new NotSupportedException("AGM4 writes 24-bit BGR pictures.");
    return new(stream);
  }

  private AgmVideoEncoder(MediaStreamInfo stream) {
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height,
      Planes: 1, BitsPerPixel: 24, Compression: unchecked((int)Codec.Value),
      ImageSize: 0, XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 24, TimeBase = stream.TimeBase, FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount, CodecPrivateData = format,
      Name = stream.Name, Language = stream.Language,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var width = this._stream.Width;
    var height = this._stream.Height;
    var picture = LosslessEncoderInput.Prepare(frame, PixelFormat.Bgr24, width, height, CodecName);
    var stride = width * 3;
    var data = new byte[12 + stride * height];
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), data.Length - 8);
    Span<byte> predictors = stackalloc byte[3];
    predictors.Clear();
    var position = 12;
    for (var y = height - 1; y >= 0; --y)
      for (var x = 0; x < stride; ++x) {
        var channel = x % 3;
        var sample = picture.PixelData[y * stride + x];
        data[position++] = unchecked((byte)(sample - predictors[channel]));
        predictors[channel] = sample;
      }
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }
}

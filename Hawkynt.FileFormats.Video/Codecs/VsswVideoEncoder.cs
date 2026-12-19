using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Bmp;
using FileFormat.Codecs.Vssw;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes the VSS Wavelet Video Codec (<c>VSSW</c>) as intra pictures the vendor's VfW driver reads.</summary>
/// <remarks>
/// The mirror of <see cref="VsswVideoDecoder"/>. Every picture is converted to BT.601 limited-range
/// 4:2:0 and written as three plane records with the 2/6 wavelet (filter 0x1A) and the plain
/// <c>value * step</c> dequantiser, the combination the vendor's encoder writes at its fastest
/// setting, at the finest step that filter allows (quality index 100, step 3). The coarsest level
/// uses escape magnitudes, which the driver reads although its own encoder never writes them; finer
/// bands use the block coding with unary magnitudes. Each plane's mean is carried in the header's
/// offset field so the transform works on centred samples.
/// <para/>
/// Sizes: the driver decodes only sides that are multiples of sixteen, and when a plane's coarsest
/// band is a single sample wide or high its synthesis reads a value the stream does not determine, so
/// sides of 16 and 32 pixels are refused as well; the smallest picture written is 48x48.
/// </remarks>
[VerifiedBy(ConformanceOracle.VendorCodec)]
public sealed class VsswVideoEncoder : IVideoCodecEncoder<VsswVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("VSSW");

  /// <summary>The quality index written: the finest step of the 2/6 filter with this dequantiser.</summary>
  private const int _QUALITY = 100;

  private const byte _MODE_WITH_ESCAPES = 0x33;
  private const int _DEQUANTISER = 1;

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;

  public static string CodecName => "VSS Wavelet Video Codec";

  public static CodecTag Codec => _Tag;

  public static VsswVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("The VSS Wavelet Video Codec can only encode a video stream.");
    var width = stream.Width;
    var height = Math.Abs(stream.Height);
    if (width % 16 != 0 || height % 16 != 0 || width < 48 || height < 48 || width > 2048 || height > 2048)
      throw new NotSupportedException(
        $"VSSW is written only at sides that are multiples of 16 from 48 to 2048 (the vendor driver reads no "
        + $"other, and 16- or 32-pixel sides leave its synthesis undetermined); {width}x{height} was asked for.");
    return new(stream, width, height);
  }

  private VsswVideoEncoder(MediaStreamInfo stream, int width, int height) {
    this._width = width;
    this._height = height;
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize,
      Width: width,
      Height: height,
      Planes: 1,
      BitsPerPixel: 24,
      Compression: unchecked((int)_Tag.Value),
      ImageSize: width * height * 3,
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = width,
      Height = height,
      BitsPerPixel = 24,
      CodecPrivateData = format,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new ArgumentException(
        $"A {frame.Width}x{frame.Height} picture was given to a VSSW stream of {this._width}x{this._height}.", nameof(frame));

    var yuv = frame.Format == PixelFormat.Yuv420P8 ? frame
      : FastRawImageConverter.Convert(frame, PixelFormat.Yuv420P8, RawImageColorInfo.Bt601Limited);
    var lumaCount = this._width * this._height;
    var chromaCount = lumaCount / 4;
    var pixels = yuv.PixelData.AsSpan();
    var output = new List<byte>(lumaCount);
    EncodePlane(output, pixels[..lumaCount], this._width, this._height);
    EncodePlane(output, pixels.Slice(lumaCount, chromaCount), this._width / 2, this._height / 2);
    EncodePlane(output, pixels.Slice(lumaCount + chromaCount, chromaCount), this._width / 2, this._height / 2);

    packet = new(this._stream.Index, output.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  /// <summary>Appends one plane record: header, then the range-coded quantised 2/6 coefficients.</summary>
  internal static void EncodePlane(List<byte> output, ReadOnlySpan<byte> samples, int width, int height) {
    var count = width * height;
    long sum = 0;
    foreach (var sample in samples[..count])
      sum += sample;
    var mean = (short)((sum + count / 2) / count);

    var values = new double[count];
    for (var i = 0; i < count; ++i)
      values[i] = samples[i] - mean;
    var levels = VsswVideoDecoder.Levels(width, height);
    VsswWavelet.Forward26(values, width, height, levels);

    var step = VsswWavelet.Step(_QUALITY, _DEQUANTISER, VsswWavelet.Filter26);
    var limit = short.MaxValue / step;
    var quantised = new short[count];
    for (var i = 0; i < count; ++i)
      quantised[i] = (short)Math.Clamp((int)Math.Round(values[i] / step, MidpointRounding.AwayFromZero), -limit, limit);

    output.Add(_MODE_WITH_ESCAPES);
    output.Add(_QUALITY);
    output.Add(VsswWavelet.Filter26);
    output.Add(_DEQUANTISER);
    Span<byte> offset = stackalloc byte[2];
    BinaryPrimitives.WriteInt16LittleEndian(offset, mean);
    output.Add(offset[0]);
    output.Add(offset[1]);
    var encoder = new VsswRangeEncoder(output);
    VsswCoefficientWriter.Write(encoder, new VsswContexts(), quantised, width, height, levels, true);
    encoder.Finish();
  }
}

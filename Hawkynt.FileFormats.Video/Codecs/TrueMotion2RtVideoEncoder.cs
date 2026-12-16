using System;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes Duck TrueMotion 2.0 Real Time (TR20) as independent YUV410 pictures.</summary>
/// <remarks>
/// The inverse of the reference decoder, not a port of an external encoder. Delta quantisation and
/// chroma subsampling are lossy. FFmpeg is the interoperability oracle.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class TrueMotion2RtVideoEncoder : IVideoCodecEncoder<TrueMotion2RtVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("TR20");
  private readonly MediaStreamInfo _stream;
  private readonly int _bits;
  private readonly int _step;

  public static string CodecName => TrueMotion2RtVideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static TrueMotion2RtVideoEncoder Create(MediaStreamInfo stream) => CreateWithOptions(stream, 4, false);

  /// <summary>Selects the fixed delta table and optional twofold horizontal decimation.</summary>
  public static TrueMotion2RtVideoEncoder CreateWithOptions(MediaStreamInfo stream, int deltaBits, bool horizontalSubsampling) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("TR20 can only encode a video stream.");
    if (!TrueMotion2RtFormat.ValidSize(stream.Width, stream.Height))
      throw new NotSupportedException($"TR20 frame size {stream.Width}x{stream.Height} is invalid or exceeds the allocation limit.");
    if (deltaBits is < 2 or > 4)
      throw new ArgumentOutOfRangeException(nameof(deltaBits), "TR20 delta width must be 2, 3 or 4.");
    return new(stream, deltaBits, horizontalSubsampling ? 2 : 1);
  }

  private TrueMotion2RtVideoEncoder(MediaStreamInfo stream, int bits, int step) {
    this._bits = bits;
    this._step = step;
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height,
      Planes: 1, BitsPerPixel: 24, Compression: unchecked((int)_Tag.Value), ImageSize: 0,
      XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", TimeBase = stream.TimeBase, FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount, Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 24, CodecPrivateData = format, Language = stream.Language, Name = stream.Name,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException($"TR20 needs a complete {width}x{height} picture.");

    var source = frame.Format == PixelFormat.Yuv410P8
      ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Yuv410P8, RawImageColorInfo.Bt601Limited);
    var bytes = TrueMotion2RtFormat.CreatePacket(width, height, this._bits, this._step);
    var payload = bytes.AsSpan(TrueMotion2RtFormat.PayloadOffset);
    var position = 0;
    this._Plane(source.GetPlaneData(0), width, width, height, true, payload, ref position);
    var stride = TrueMotion2RtFormat.ChromaSize(width);
    this._Plane(source.GetPlaneData(1), stride, width / 4, height / 4, false, payload, ref position);
    this._Plane(source.GetPlaneData(2), stride, width / 4, height / 4, false, payload, ref position);
    packet = new(this._stream.Index, bytes, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }

  private void _Plane(
    ReadOnlySpan<byte> source, int stride, int width, int height, bool luma,
    Span<byte> payload, ref int position) {
    if (width == 0 || height == 0)
      return;
    var deltas = TrueMotion2RtFormat.Deltas(this._bits);
    var previous = new byte[width];
    if (!luma)
      Array.Fill(previous, (byte)128);

    for (var y = 0; y < height; ++y) {
      var difference = 0;
      for (var x = 0; x < width; x += this._step) {
        var target = source[y * stride + x];
        var bestIndex = 0;
        var bestError = int.MaxValue;
        var bestDrift = int.MaxValue;
        var bestSample = 0;
        for (var i = 0; i < deltas.Length; ++i) {
          var nextDifference = difference + deltas[i];
          var sample = Math.Clamp(previous[x] + nextDifference, 0, 255);
          var error = Math.Abs(target - TrueMotion2RtFormat.Correct(sample, luma));
          // Break ties towards the smallest cumulative predictor overshoot.
          var drift = Math.Abs(previous[x] + nextDifference - sample);
          if (error > bestError || error == bestError && drift >= bestDrift)
            continue;
          bestIndex = i;
          bestError = error;
          bestDrift = drift;
          bestSample = sample;
        }
        TrueMotion2RtFormat.WriteIndex(payload, ref position, this._bits, bestIndex);
        difference += deltas[bestIndex];
        previous[x] = (byte)bestSample;
      }
    }
  }
}

using System;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes independent AUR2 frames with a packet-local uniform delta table.</summary>
/// <remarks>Native YUV samples are quantized to multiples of sixteen, with absolute error at most fifteen.</remarks>
// The FFmpeg oracle fixture exists; no successful external run has been recorded yet.
[VerifiedBy(ConformanceOracle.None)]
public sealed class Aura2VideoEncoder : IVideoCodecEncoder<Aura2VideoEncoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("AUR2");
  private readonly MediaStreamInfo _stream;
  private readonly int _samples;

  private Aura2VideoEncoder(MediaStreamInfo stream) {
    this._samples = Aura2VideoDecoder.ValidateGeometry(stream);
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height,
      Planes: 1, BitsPerPixel: 16, Compression: unchecked((int)_Tag.Value),
      ImageSize: 0, XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 16, CodecPrivateData = format, TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => Aura2VideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;
  public static Aura2VideoEncoder Create(MediaStreamInfo stream) => new(stream);
  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height)
      throw new InvalidDataException($"AUR2 geometry is fixed at {width}x{height}.");

    var planes = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv422P8, width / 2, height);
    var data = new byte[48 + this._samples];
    for (var i = 0; i < 48; ++i)
      data[i] = (byte)((i & 15) << 4);

    var chromaWidth = width / 2;
    for (var row = 0; row < height; ++row) {
      var y = planes.AsSpan(row * width, width);
      var u = planes.AsSpan(this._samples + row * chromaWidth, chromaWidth);
      var v = planes.AsSpan(this._samples + this._samples / 2 + row * chromaWidth, chromaWidth);
      var line = data.AsSpan(48 + row * width, width);
      var lastY = _Quantize(y[0]);
      var lastU = _Quantize(u[0]);
      var lastV = _Quantize(v[0]);
      var secondY = _Quantize(y[1]);
      line[0] = (byte)((lastU << 4) | lastY);
      line[1] = (byte)((lastV << 4) | _Delta(lastY, secondY));
      lastY = secondY;
      for (var x = 2; x < width; x += 2) {
        var nextU = _Quantize(u[x / 2]);
        var nextV = _Quantize(v[x / 2]);
        var nextY = _Quantize(y[x]);
        secondY = _Quantize(y[x + 1]);
        line[x] = (byte)((_Delta(lastU, nextU) << 4) | _Delta(lastY, nextY));
        line[x + 1] = (byte)((_Delta(lastV, nextV) << 4) | _Delta(nextY, secondY));
        (lastU, lastV, lastY) = (nextU, nextV, secondY);
      }
    }

    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }

  private static int _Quantize(byte sample) => Math.Min(15, (sample + 8) >> 4);
  private static int _Delta(int previous, int next) => (next - previous) & 15;
}

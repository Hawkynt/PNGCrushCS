using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using FileFormat.Bmp;
using FileFormat.Codecs.Lead;
using FileFormat.Codecs.Mpeg;
using FileFormat.Codecs.Mpeg4;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent LEAD MCMP 4:4:4 eight-bit intra pictures.</summary>
/// <remarks>
/// Derived from the decoder's documented syntax; no upstream encoder is available.
/// Writes progressive mode 0x2000 at quantizer 1, with edge replication. Lossy DCT quantization.
/// FFmpeg decodes the AVI it writes to within one level of this package's decoder.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class LeadVideoEncoder : IVideoCodecEncoder<LeadVideoEncoder> {
  private const int _QUALITY = 1;
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LEAD");
  private readonly MediaStreamInfo _stream;

  private LeadVideoEncoder(MediaStreamInfo stream) {
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height,
      Planes: 1, BitsPerPixel: 24, Compression: unchecked((int)_Tag.Value), ImageSize: 0,
      XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0);
    // The reference decoder requires twenty bytes of private data, but reads no fields from it.
    var format = new byte[BitmapInfoHeader.StructSize + 20];
    header.WriteTo(format);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, BitsPerPixel = 24,
      DeclaredFrameCount = stream.DeclaredFrameCount, CodecPrivateData = format,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => "LEAD MCMP";
  public static CodecTag Codec => _Tag;

  public static LeadVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Width <= 0 || stream.Height <= 0
        || (long)stream.Width * stream.Height > int.MaxValue / 3)
      throw new NotSupportedException("LEAD MCMP requires a nonempty video picture of representable size.");
    if (stream.BitsPerPixel is not (0 or 24))
      throw new NotSupportedException("LEAD MCMP writes eight-bit 4:4:4 (24 bits per pixel).");

    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("LEAD MCMP input does not match the declared picture geometry.");

    var pixels = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv444P8, width, height);
    var planeLength = width * height;
    var bits = new MpegBitWriter();
    Span<int> predictors = stackalloc int[3];
    predictors.Clear();
    Span<int> samples = stackalloc int[64];
    Span<double> coefficients = stackalloc double[64];

    for (var y = 0; y < height; y += 8)
    for (var x = 0; x < width; x += 8)
    for (var plane = 0; plane < 3; ++plane) {
      for (var by = 0; by < 8; ++by)
      for (var bx = 0; bx < 8; ++bx)
        samples[by * 8 + bx] = pixels[plane * planeLength + Math.Min(y + by, height - 1) * width + Math.Min(x + bx, width - 1)] - 128;

      MpegForwardDct.Transform(samples, coefficients);
      _EncodeBlock(bits, coefficients, ref predictors[plane], plane != 0);
    }

    var header = new byte[8];
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 0x2000);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), _QUALITY);
    var output = new List<byte>(header);
    foreach (var value in bits.ToArray()) {
      output.Add((byte)(value ^ 0x80));
      if (value == 255)
        output.Add(0x80);
    }

    packet = new(this._stream.Index, output.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private static void _EncodeBlock(MpegBitWriter bits, ReadOnlySpan<double> coefficients, ref int predictor, bool chroma) {
    var dc = chroma ? LeadTables.ChromaDc : LeadTables.LumaDc;
    var ac = chroma ? LeadTables.ChromaAc : LeadTables.LumaAc;
    var current = _Quantize(coefficients[0], chroma, 0);
    var difference = current - predictor;
    predictor = current;
    var size = _Category(difference);
    dc.Write(bits, size);
    _WriteMagnitude(bits, difference, size);

    var run = 0;
    for (var i = 1; i < 64; ++i) {
      var position = Mpeg4Quantisation.ZigZag[i];
      var value = _Quantize(coefficients[position], chroma, position);
      if (value == 0) {
        ++run;
        continue;
      }

      while (run >= 16) {
        ac.Write(bits, 0xf0);
        run -= 16;
      }

      size = _Category(value);
      ac.Write(bits, (run << 4) | size);
      _WriteMagnitude(bits, value, size);
      run = 0;
    }

    if (run != 0)
      ac.Write(bits, 0);
  }

  private static int _Quantize(double coefficient, bool chroma, int position)
    => (int)Math.Round(coefficient / LeadTables.QuantizeStep(chroma, position, _QUALITY), MidpointRounding.AwayFromZero);

  private static int _Category(int value) => value == 0 ? 0 : 32 - BitOperations.LeadingZeroCount((uint)Math.Abs(value));

  private static void _WriteMagnitude(MpegBitWriter bits, int value, int size) {
    if (size != 0)
      bits.WriteBits(value < 0 ? value + (1 << size) - 1 : value, size);
  }
}

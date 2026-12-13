using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Encodes progressive version-0 PGVV pictures at a fixed quantizer multiplier.</summary>
/// <remarks>The writer has not yet been read by the Radius component or an external decoder.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class RadiusStudioVideoEncoder : IVideoCodecEncoder<RadiusStudioVideoEncoder> {
  private const int _Multiplier = 10;
  private readonly MediaStreamInfo _stream;

  private RadiusStudioVideoEncoder(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("PGVV can only encode video.");
    RadiusStudioCoding.ValidateGeometry(stream.Width, stream.Height);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 24,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => RadiusStudioVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("PGVV");
  public static RadiusStudioVideoEncoder Create(MediaStreamInfo stream) => new(stream);
  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("PGVV input picture has invalid geometry or pixel data.");
    if (frame.Format != PixelFormat.Rgb24)
      throw new NotSupportedException("PGVV writer currently accepts RGB24 input only.");

    var planes = JpegColorConverter.RgbToYCbCr(frame.ToRgb24(), width, height);
    var cb = JpegColorConverter.Downsample(planes[1], width, height, 2, 1);
    var cr = JpegColorConverter.Downsample(planes[2], width, height, 2, 1);
    var chromaWidth = (width + 1) / 2;
    var yQuant = RadiusStudioCoding.Quantization(JpegStandardTables.LuminanceQuantTable, _Multiplier);
    var cQuant = RadiusStudioCoding.Quantization(JpegStandardTables.ChrominanceQuantTable, _Multiplier);
    var samples = new byte[64];
    var natural = new short[64];
    var zigzag = new short[64];
    using var entropy = new MemoryStream();
    var writer = new JpegBitWriter(entropy);
    var yDc = 0;
    var cDc = 0;
    for (var row = 0; row < height; row += 8)
      for (var x = 0; x < width; x += 16) {
        _WriteBlock(writer, planes[0], width, height, x, row, yQuant, false, samples, natural, zigzag, ref yDc);
        _WriteBlock(writer, planes[0], width, height, x + 8, row, yQuant, false, samples, natural, zigzag, ref yDc);
        _WriteBlock(writer, cb, chromaWidth, height, x / 2, row, cQuant, true, samples, natural, zigzag, ref cDc);
        _WriteBlock(writer, cr, chromaWidth, height, x / 2, row, cQuant, true, samples, natural, zigzag, ref cDc);
      }
    writer.FlushBits();

    // The existing JPEG entropy writer inserts a zero after each FF. PGVV has no markers
    // and stores the original byte directly, so remove exactly those inserted zeros.
    var stuffed = entropy.ToArray();
    var count = 0;
    for (var i = 0; i < stuffed.Length; ++i) {
      var value = stuffed[i];
      stuffed[count++] = value;
      if (value == 0xFF)
        ++i;
    }

    var data = new byte[Math.Max(RadiusStudioCoding.Alignment, checked(16 + count))];
    BinaryPrimitives.WriteUInt32BigEndian(data, (uint)count);
    data[11] = _Multiplier;
    stuffed.AsSpan(0, count).CopyTo(data.AsSpan(16));
    packet = new(this._stream.Index, data, presentationTimestamp, presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private static void _WriteBlock(JpegBitWriter writer, byte[] plane, int width, int height, int x, int row,
    int[] quant, bool chroma, byte[] samples, short[] natural, short[] zigzag, ref int predictor) {
    for (var dy = 0; dy < 8; ++dy)
      for (var dx = 0; dx < 8; ++dx)
        samples[dy * 8 + dx] = plane[Math.Min(row + dy, height - 1) * width + Math.Min(x + dx, width - 1)];

    // ForwardDctQuantize consumes natural-order quantizers, while entropy uses zigzag order.
    // Reorder once into a stack-independent array accepted by the shared image implementation.
    var naturalQuant = new int[64];
    for (var i = 0; i < 64; ++i)
      naturalQuant[JpegZigZag.Order[i]] = quant[i];
    JpegDct.ForwardDctQuantize(samples, 0, 8, naturalQuant, natural);
    for (var i = 0; i < 64; ++i)
      zigzag[i] = natural[JpegZigZag.Order[i]];
    JpegHuffmanEncoder.EncodeDc(writer, chroma ? RadiusStudioCoding.ChromaDc : RadiusStudioCoding.LumaDc, zigzag[0] - predictor);
    predictor = zigzag[0];
    JpegHuffmanEncoder.EncodeAcBlock(writer, chroma ? RadiusStudioCoding.ChromaAc : RadiusStudioCoding.LumaAc, zigzag, 1, 63);
  }
}

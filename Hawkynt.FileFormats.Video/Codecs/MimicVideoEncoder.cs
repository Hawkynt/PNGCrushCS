using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Mimic;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes Mimic key pictures and repeat-only inter pictures at a fixed quality of 8000.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class MimicVideoEncoder : IVideoCodecEncoder<MimicVideoEncoder> {

  private const int _QUALITY = 8000;
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LM20");
  private readonly MediaStreamInfo _stream;
  private byte[]? _previous;
  private int _sinceKey;

  private MimicVideoEncoder(MediaStreamInfo stream) {
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 24, TimeBase = stream.TimeBase, FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount, Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => "Mimic";
  public static CodecTag Codec => _Tag;

  public static bool Accepts(MediaStreamInfo stream) => MimicVideoDecoder.Accepts(stream);

  public static MimicVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || !MimicTables.LegalSize(stream.Width, stream.Height))
      throw new NotSupportedException($"Mimic requires video of 160x120 or 320x240; received {stream.Width}x{stream.Height}.");
    if (stream.BitsPerPixel is not (0 or 12 or 24))
      throw new NotSupportedException($"Mimic does not support {stream.BitsPerPixel} bits per pixel.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("Mimic frame has invalid geometry or insufficient samples.");
    var picture = frame.Format == PixelFormat.Yuv420P8 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Yuv420P8);
    var pixels = picture.PixelData.AsSpan(0, width * height * 3 / 2);
    var inter = this._sinceKey < 11 && this._previous != null && pixels.SequenceEqual(this._previous);
    var bits = new MpegBitWriter();
    Span<int> samples = stackalloc int[64];
    Span<double> coefficients = stackalloc double[64];

    foreach (var plane in new[] { 0, 2, 1 }) {
      var chroma = plane != 0;
      var stride = chroma ? width / 2 : width;
      var rows = chroma ? height / 2 : height;
      var start = chroma ? width * height + (plane - 1) * width * height / 4 : 0;
      var scale = MimicTables.Scale(_QUALITY, chroma);
      for (var y = 0; y < rows; y += 8)
        for (var x = 0; x < stride; x += 8) {
          if (inter) {
            bits.WriteBit(chroma ? 0 : 1);
            continue;
          }

          for (var row = 0; row < 8; ++row)
            for (var col = 0; col < 8; ++col)
              samples[row * 8 + col] = pixels[start + Math.Max(0, rows - 1 - y - row) * stride + x + col];
          MpegForwardDct.Transform(samples, coefficients);
          bits.WriteBits(Math.Clamp((int)Math.Round(coefficients[0] / 8), 0, 255), 8);

          var run = 0;
          for (var pos = 1; pos < 64; ++pos) {
            var step = pos < 3 ? 16d : scale / 1001d;
            var value = Math.Clamp((int)Math.Round(coefficients[MimicTables.Scan[pos]] / step), -127, 127);
            if (value == 0) {
              ++run;
              continue;
            }

            var magnitude = Math.Abs(value);
            var length = 1;
            while (magnitude >= (1 << length))
              ++length;
            var symbol = (length << 4) | run;
            // A long gap cannot be represented by this fixed table. End the block instead.
            if (run > 15 || !MimicTables.HasSymbol(symbol))
              break;
            MimicTables.WriteSymbol(bits, symbol);
            bits.WriteBits((((1 << length) - 1 - magnitude) << 1) | (value > 0 ? 1 : 0), length);
            run = 0;
            if (pos == 63)
              goto FinishedBlock;
          }
          MimicTables.WriteSymbol(bits, 0);
          FinishedBlock:;
        }
    }

    var payload = bits.ToArray();
    Array.Resize(ref payload, (payload.Length + 3) & ~3);
    MimicTables.SwapWords(payload);
    var data = new byte[20 + payload.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(data, 256);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), _QUALITY);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), (ushort)height);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), inter ? 1u : 0u);
    data[16] = 64;
    payload.CopyTo(data, 20);

    this._previous = pixels.ToArray();
    this._sinceKey = inter ? this._sinceKey + 1 : 0;
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: !inter);
    return true;
  }
}

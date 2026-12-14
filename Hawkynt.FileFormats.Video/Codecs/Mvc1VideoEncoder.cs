using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes intra-only MVC1 pictures with deterministic RGB555 two-means block fitting.</summary>
/// <remarks>
/// Both the two-colour and the four-quadrant eight-colour modes are considered; the longer mode
/// is selected only when it reduces squared RGB555 error. Odd dimensions replicate the last
/// row/column and the stream description gives the padded dimensions. Alpha is discarded.
/// The native SGI Movie wrapper is tracked in #1489; external verification is not yet established.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class Mvc1VideoEncoder : IVideoCodecEncoder<Mvc1VideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly int _sourceWidth;
  private readonly int _sourceHeight;

  private Mvc1VideoEncoder(MediaStreamInfo stream, int width, int height) {
    this._sourceWidth = stream.Width;
    this._sourceHeight = stream.Height;
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
      CodecId = "mvc1", Width = width, Height = height, BitsPerPixel = 16,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => Mvc1VideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("mvc1");

  public static bool Accepts(MediaStreamInfo stream) => Mvc1VideoDecoder.Accepts(stream);

  public static Mvc1VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("MVC1 only encodes video streams.");
    var (width, height) = Mvc1Block.Geometry(stream.Width, stream.Height);
    if (stream.BitsPerPixel is not (0 or 15 or 16))
      throw new NotSupportedException($"MVC1 encodes RGB555, not {stream.BitsPerPixel} bits per pixel.");
    return new(stream, width, height);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._sourceWidth || frame.Height != this._sourceHeight || !frame.HasEnoughPixelData)
      throw new InvalidDataException("MVC1 source geometry or pixel data does not match the requested stream.");

    var picture = FastRawImageConverter.Convert(frame, PixelFormat.Bgr24);
    var width = this._stream.Width;
    var height = this._stream.Height;
    using var output = new MemoryStream();
    Span<int> samples = stackalloc int[16];
    Span<int> quadrant = stackalloc int[4];
    Span<int> colours = stackalloc int[8];
    Span<byte> block = stackalloc byte[18];
    for (var y = 0; y < height; y += 4)
      for (var x = 0; x < width; x += 4) {
        for (var row = 0; row < 4; ++row)
          for (var column = 0; column < 4; ++column) {
            var index = (Math.Min(y + row, this._sourceHeight - 1) * this._sourceWidth
              + Math.Min(x + column, this._sourceWidth - 1)) * 3;
            samples[row * 4 + column] = Mvc1Block.Pack(picture.PixelData.AsSpan(index, 3));
          }

        var (first, second, error) = Mvc1Block.Fit(samples);
        var quadrantError = 0;
        if (error != 0)
          for (var q = 0; q < 4; ++q) {
            var start = q / 2 * 8 + q % 2 * 2;
            quadrant[0] = samples[start];
            quadrant[1] = samples[start + 1];
            quadrant[2] = samples[start + 4];
            quadrant[3] = samples[start + 5];
            var (a, b, e) = Mvc1Block.Fit(quadrant);
            colours[q * 2] = a;
            colours[q * 2 + 1] = b;
            quadrantError += e;
          }

        var extended = quadrantError < error;
        if (!extended) {
          colours[0] = first;
          colours[1] = second;
        }

        var mask = 0;
        for (var row = 0; row < 4; ++row)
          for (var column = 0; column < 4; ++column) {
            var pair = extended ? Mvc1Block.Pair(column, row) : 0;
            var sample = samples[row * 4 + column];
            if (Mvc1Block.Distance(sample, colours[pair]) <= Mvc1Block.Distance(sample, colours[pair + 1]))
              mask |= 1 << (row * 4 + column);
          }

        BinaryPrimitives.WriteUInt16BigEndian(block, (ushort)mask);
        var count = extended ? 8 : 2;
        for (var i = 0; i < count; ++i)
          BinaryPrimitives.WriteUInt16BigEndian(block[(2 + 2 * i)..], (ushort)(colours[i] | (extended && i == 0 ? 0x8000 : 0)));
        output.Write(block[..(2 + count * 2)]);
      }

    packet = new(this._stream.Index, output.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }
}

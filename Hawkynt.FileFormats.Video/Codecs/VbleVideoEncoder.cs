using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes the VBLE lossless YUV 4:2:0 codec (<c>VBLE</c>).</summary>
/// <remarks>
/// Inverse of <see cref="VbleVideoDecoder"/> and verified frame-for-frame against FFmpeg's
/// LGPL-2.1-or-later <c>libavcodec/vble.c</c> decoder.
/// <para/>
/// Each packet opens with a four-byte little-endian version (<c>1</c>), followed by a little-endian
/// bitstream storing the reverse-unary residual bit lengths for every Y, U, and V sample first, and
/// then all non-zero residual payload bits in the same sample order. Each plane uses left prediction
/// on row 0 and the lossless median predictor (<c>median(left, above, (left + above - aboveLeft) &amp; 0xFF)</c>)
/// on subsequent rows. Every frame is intra-coded.
/// <para/>
/// <see cref="PixelFormat.Yuv420P8"/> input is preserved sample for sample. Other formats are
/// converted through the package's shared YUV 4:2:0 conversion path. Odd dimensions are refused by
/// name to match the decoder's requirement for complete 2x2 chroma groups.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class VbleVideoEncoder : IVideoCodecEncoder<VbleVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("VBLE");

  private readonly MediaStreamInfo _stream;
  private readonly Yuv420Packing _packing;
  private readonly int _width;
  private readonly int _height;
  private readonly int _chromaWidth;
  private readonly int _chromaHeight;
  private readonly int _sampleCount;

  private VbleVideoEncoder(MediaStreamInfo stream, Yuv420Packing packing) {
    this._packing = packing;
    this._width = stream.Width;
    this._height = stream.Height;
    this._chromaWidth = stream.Width / 2;
    this._chromaHeight = stream.Height / 2;
    this._sampleCount = packing.FrameBytes;
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 12,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "VBLE Lossless Codec";

  public static CodecTag Codec => _Tag;

  public static VbleVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("VBLE can only encode a video stream.");

    var packing = Yuv420Packing.For(stream, Yuv420Order.PlanarCbCr, "VBLE");
    if ((long)stream.Width * stream.Height * 3 / 2 > int.MaxValue)
      throw new InvalidDataException($"VBLE stream {stream.Index} is too large to hold in one managed frame.");

    return new(stream, packing);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"VBLE geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException(
        "The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    var planes = this._packing.PlanesOf(frame);
    var lumaLength = this._width * this._height;
    var chromaLength = this._chromaWidth * this._chromaHeight;

    var lengths = new byte[this._sampleCount];
    var payloads = new byte[this._sampleCount];

    var offset = 0;
    _PredictPlane(planes.AsSpan(0, lumaLength), this._width, this._height, lengths.AsSpan(offset, lumaLength), payloads.AsSpan(offset, lumaLength));
    offset += lumaLength;
    _PredictPlane(planes.AsSpan(lumaLength, chromaLength), this._chromaWidth, this._chromaHeight, lengths.AsSpan(offset, chromaLength), payloads.AsSpan(offset, chromaLength));
    offset += chromaLength;
    _PredictPlane(planes.AsSpan(lumaLength + chromaLength, chromaLength), this._chromaWidth, this._chromaHeight, lengths.AsSpan(offset, chromaLength), payloads.AsSpan(offset, chromaLength));

    var writer = new LittleEndianBitWriter(this._sampleCount);
    for (var i = 0; i < this._sampleCount; ++i)
      writer.WriteReverseUnary(lengths[i]);
    for (var i = 0; i < this._sampleCount; ++i) {
      var length = lengths[i];
      if (length != 0)
        writer.WriteBits(payloads[i], length);
    }

    var bitstream = writer.ToArray();
    var data = new byte[4 + bitstream.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(data, 1);
    bitstream.CopyTo(data, 4);

    packet = new(
      this._stream.Index,
      data,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  private static void _PredictPlane(
    ReadOnlySpan<byte> plane,
    int width,
    int height,
    Span<byte> lengths,
    Span<byte> payloads
  ) {
    for (var row = 0; row < height; ++row) {
      var rowAt = row * width;
      for (var column = 0; column < width; ++column) {
        int prediction;
        if (row == 0) {
          prediction = column == 0 ? 0 : plane[rowAt + column - 1];
        } else {
          var aboveAt = rowAt - width + column;
          var leftValue = column == 0 ? 0 : plane[rowAt + column - 1];
          var above = plane[aboveAt];
          var aboveLeft = column == 0 ? plane[rowAt - width] : plane[aboveAt - 1];
          var gradient = (leftValue + above - aboveLeft) & 0xFF;
          prediction = _Median(leftValue, above, gradient);
        }

        var diff = unchecked((sbyte)(plane[rowAt + column] - prediction));
        if (diff == 0) {
          lengths[rowAt + column] = 0;
          payloads[rowAt + column] = 0;
          continue;
        }

        var encoded = diff > 0 ? diff * 2 : (-diff * 2) - 1;
        var length = BitOperations.Log2((uint)(encoded + 1));
        var payload = (encoded + 1) - (1 << length);
        lengths[rowAt + column] = (byte)length;
        payloads[rowAt + column] = (byte)payload;
      }
    }
  }

  private static int _Median(int a, int b, int c) {
    if (a > b)
      (a, b) = (b, a);
    if (c < a)
      return a;
    if (c > b)
      return b;
    return c;
  }

  private sealed class LittleEndianBitWriter {
    private readonly List<byte> _bytes;
    private int _bitPosition;

    internal LittleEndianBitWriter(int initialCapacity) => this._bytes = new(Math.Max(16, initialCapacity / 2));

    internal void WriteReverseUnary(int length) {
      if (length > 0)
        this.WriteBits(0, length);
      this.WriteBits(1, 1);
    }

    internal void WriteBits(uint value, int count) {
      for (var i = 0; i < count; ++i) {
        var byteIndex = this._bitPosition >> 3;
        var bitIndex = this._bitPosition & 7;
        if (byteIndex == this._bytes.Count)
          this._bytes.Add(0);
        if (((value >> i) & 1) != 0)
          this._bytes[byteIndex] |= (byte)(1 << bitIndex);
        ++this._bitPosition;
      }
    }

    internal byte[] ToArray() => [.. this._bytes];
  }
}

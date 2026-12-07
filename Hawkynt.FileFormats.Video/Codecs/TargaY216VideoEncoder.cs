using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Pinnacle TARGA CineWave YUV16 (<c>Y216</c>): 4-pixel-aligned little-endian 14-bit samples
/// in <c>U0 Y0 V0 Y1</c> order matching <see cref="TargaY216VideoDecoder"/> and FFmpeg's LGPL-2.1-or-later
/// <c>libavcodec/targa_y216dec.c</c>.
/// </summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class TargaY216VideoEncoder : IVideoCodecEncoder<TargaY216VideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("Y216");

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly int _alignedWidth;

  private TargaY216VideoEncoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._alignedWidth = (stream.Width + 3) & ~3;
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
      BitsPerPixel = 32,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => TargaY216VideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static TargaY216VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Y216 can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new NotSupportedException($"Y216 requires positive dimensions; received {stream.Width}x{stream.Height}.");
    if ((stream.Width & 1) != 0)
      throw new NotSupportedException($"Y216 4:2:2 requires an even width; received {stream.Width}x{stream.Height}.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException($"Y216 geometry is {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data.");

    var source = frame.Format == PixelFormat.Yuv422P16
      ? frame
      : FastRawImageConverter.Convert(frame, PixelFormat.Yuv422P16, RawImageColorInfo.Bt601Limited);

    var chromaWidth = this._width / 2;
    var yBytes = checked(this._width * this._height * 2);
    var cBytes = checked(chromaWidth * this._height * 2);
    var src = source.PixelData.AsSpan();
    var srcY = src[..yBytes];
    var srcU = src.Slice(yBytes, cBytes);
    var srcV = src.Slice(yBytes + cBytes, cBytes);

    var rowBytes = checked(this._alignedWidth * 4);
    var dst = new byte[checked(rowBytes * this._height)];

    for (var row = 0; row < this._height; ++row) {
      var dRow = dst.AsSpan(row * rowBytes, rowBytes);
      var yRow = row * this._width;
      var cRow = row * chromaWidth;

      for (var j = 0; j < chromaWidth; ++j) {
        var u16 = BinaryPrimitives.ReadUInt16LittleEndian(srcU.Slice((cRow + j) * 2, 2));
        var y0_16 = BinaryPrimitives.ReadUInt16LittleEndian(srcY.Slice((yRow + j * 2) * 2, 2));
        var v16 = BinaryPrimitives.ReadUInt16LittleEndian(srcV.Slice((cRow + j) * 2, 2));
        var y1_16 = BinaryPrimitives.ReadUInt16LittleEndian(srcY.Slice((yRow + j * 2 + 1) * 2, 2));

        // Store the top 14 bits in bits 0..13 so ((v << 2) | (v >> 14)) reconstructs the 14-bit sample cleanly.
        var o = j * 8;
        BinaryPrimitives.WriteUInt16LittleEndian(dRow[o..], (ushort)(u16 >> 2));
        BinaryPrimitives.WriteUInt16LittleEndian(dRow[(o + 2)..], (ushort)(y0_16 >> 2));
        BinaryPrimitives.WriteUInt16LittleEndian(dRow[(o + 4)..], (ushort)(v16 >> 2));
        BinaryPrimitives.WriteUInt16LittleEndian(dRow[(o + 6)..], (ushort)(y1_16 >> 2));
      }
    }

    packet = new(
      StreamIndex: this._stream.Index,
      Data: dst,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}

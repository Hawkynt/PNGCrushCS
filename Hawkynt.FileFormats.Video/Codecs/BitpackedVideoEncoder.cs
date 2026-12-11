using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes RFC 4175 / SMPTE ST 2110 Bitpacked 10-bit YUV 4:2:2 video (<c>BPCK</c>, 20 bits per pixel,
/// five bytes per two pixels MSB-first <c>U0 Y0 V0 Y1</c>).
/// </summary>
/// <remarks>
/// Packing matches RFC 4175 and FFmpeg's LGPL-2.1-or-later <c>libavcodec/bitpacked_enc.c</c>.
/// Lossless for <see cref="PixelFormat.Yuv422P10"/> inputs.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class BitpackedVideoEncoder : IVideoCodecEncoder<BitpackedVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("BPCK");

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;

  private BitpackedVideoEncoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "bitpacked",
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 20,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => BitpackedVideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static BitpackedVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Bitpacked can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new NotSupportedException($"Bitpacked requires positive dimensions; received {stream.Width}x{stream.Height}.");
    if ((stream.Width & 1) != 0)
      throw new NotSupportedException($"Bitpacked 4:2:2 requires an even width; received {stream.Width}x{stream.Height}.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException($"Bitpacked geometry is {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data.");

    var source = frame.Format == PixelFormat.Yuv422P10
      ? frame
      : FastRawImageConverter.Convert(frame, PixelFormat.Yuv422P10, RawImageColorInfo.Bt601Limited);

    var chromaWidth = this._width / 2;
    var yBytes = checked(this._width * this._height * 2);
    var cBytes = checked(chromaWidth * this._height * 2);
    var src = source.PixelData.AsSpan();
    var srcY = src[..yBytes];
    var srcU = src.Slice(yBytes, cBytes);
    var srcV = src.Slice(yBytes + cBytes, cBytes);

    var packed = new byte[checked(chromaWidth * 5 * this._height)];
    var dstOff = 0;

    for (var row = 0; row < this._height; ++row) {
      var yRow = row * this._width;
      var cRow = row * chromaWidth;
      for (var col = 0; col < chromaWidth; ++col) {
        var u = Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(srcU.Slice((cRow + col) * 2, 2)), 1023);
        var y0 = Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(srcY.Slice((yRow + col * 2) * 2, 2)), 1023);
        var v = Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(srcV.Slice((cRow + col) * 2, 2)), 1023);
        var y1 = Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(srcY.Slice((yRow + col * 2 + 1) * 2, 2)), 1023);

        packed[dstOff] = (byte)(u >> 2);
        packed[dstOff + 1] = (byte)(((u & 0x03) << 6) | (y0 >> 4));
        packed[dstOff + 2] = (byte)(((y0 & 0x0F) << 4) | (v >> 6));
        packed[dstOff + 3] = (byte)(((v & 0x3F) << 2) | (y1 >> 8));
        packed[dstOff + 4] = (byte)(y1 & 0xFF);
        dstOff += 5;
      }
    }

    packet = new(
      StreamIndex: this._stream.Index,
      Data: packed,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}

using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Pinnacle TARGA CineWave YUV16 (<c>Y216</c>): 4-pixel-aligned little-endian 14-bit samples
/// in <c>U0 Y0 V0 Y1</c> order expanded to <see cref="PixelFormat.Yuv422P16"/>.
/// </summary>
/// <remarks>
/// Sample ordering, 4-pixel row alignment, and 14-to-16-bit expansion (<c>(v &lt;&lt; 2) | (v &gt;&gt; 14)</c>)
/// match FFmpeg's LGPL-2.1-or-later <c>libavcodec/targa_y216dec.c</c>.
/// </remarks>
public sealed class TargaY216VideoDecoder : IVideoCodecDecoder<TargaY216VideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("Y216");

  private readonly int _width;
  private readonly int _height;
  private readonly int _alignedWidth;

  private TargaY216VideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._alignedWidth = (width + 3) & ~3;
  }

  public static string CodecName => "Pinnacle TARGA CineWave YUV16";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(_Tag)
          || string.Equals(stream.CodecId, "targa_y216", StringComparison.OrdinalIgnoreCase));
  }

  public static TargaY216VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException($"Y216 requires positive dimensions; received {stream.Width}x{stream.Height}.");
    if ((stream.Width & 1) != 0)
      throw new NotSupportedException($"Y216 4:2:2 requires an even width; received {stream.Width}x{stream.Height}.");

    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var src = packet.Data.Span;
    var rowBytes = checked(this._alignedWidth * 4);
    var required = checked(rowBytes * this._height);
    if (src.Length < required)
      throw new InvalidDataException($"Y216 requires at least {required} bytes; received {src.Length}.");

    var chromaWidth = this._width / 2;
    var yBytes = checked(this._width * this._height * 2);
    var cBytes = checked(chromaWidth * this._height * 2);
    var dst = new byte[yBytes + 2 * cBytes];
    var dstY = dst.AsSpan(0, yBytes);
    var dstU = dst.AsSpan(yBytes, cBytes);
    var dstV = dst.AsSpan(yBytes + cBytes, cBytes);

    for (var row = 0; row < this._height; ++row) {
      var sRow = src.Slice(row * rowBytes, rowBytes);
      var yRow = row * this._width;
      var cRow = row * chromaWidth;

      for (var j = 0; j < chromaWidth; ++j) {
        var o = j * 8;
        var rawU = BinaryPrimitives.ReadUInt16LittleEndian(sRow[o..]);
        var rawY0 = BinaryPrimitives.ReadUInt16LittleEndian(sRow[(o + 2)..]);
        var rawV = BinaryPrimitives.ReadUInt16LittleEndian(sRow[(o + 4)..]);
        var rawY1 = BinaryPrimitives.ReadUInt16LittleEndian(sRow[(o + 6)..]);

        var u = (ushort)((rawU << 2) | (rawU >> 14));
        var y0 = (ushort)((rawY0 << 2) | (rawY0 >> 14));
        var v = (ushort)((rawV << 2) | (rawV >> 14));
        var y1 = (ushort)((rawY1 << 2) | (rawY1 >> 14));

        BinaryPrimitives.WriteUInt16LittleEndian(dstU.Slice((cRow + j) * 2, 2), u);
        BinaryPrimitives.WriteUInt16LittleEndian(dstY.Slice((yRow + j * 2) * 2, 2), y0);
        BinaryPrimitives.WriteUInt16LittleEndian(dstV.Slice((cRow + j) * 2, 2), v);
        BinaryPrimitives.WriteUInt16LittleEndian(dstY.Slice((yRow + j * 2 + 1) * 2, 2), y1);
      }
    }

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Yuv422P16,
      PixelData = dst,
    };
    return true;
  }
}

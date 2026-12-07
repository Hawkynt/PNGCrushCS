using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes RFC 4175 / SMPTE ST 2110 Bitpacked YUV 4:2:2 video (<c>BPCK</c> / <c>bitpacked</c> /
/// 20-bit <c>UYVY</c>): 10-bit MSB-first packed <c>U0 Y0 V0 Y1</c> (5 bytes per 2 pixels) or 8-bit
/// <c>UYVY</c> passthrough (4 bytes per 2 pixels).
/// </summary>
/// <remarks>
/// Cross-checked against RFC 4175 and FFmpeg's LGPL-2.1-or-later <c>libavcodec/bitpacked_dec.c</c>.
/// </remarks>
public sealed class BitpackedVideoDecoder : IVideoCodecDecoder<BitpackedVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("BPCK");
  private static readonly CodecTag _UyvyTag = CodecTag.FromCharacters("UYVY");

  private readonly int _width;
  private readonly int _height;
  private readonly bool _is10Bit;

  private BitpackedVideoDecoder(int width, int height, bool is10Bit) {
    this._width = width;
    this._height = height;
    this._is10Bit = is10Bit;
  }

  public static string CodecName => "Bitpacked (RFC 4175 YUV 4:2:2)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      return false;

    return stream.Codec.EqualsIgnoringCase(_Tag)
      || string.Equals(stream.CodecId, "bitpacked", StringComparison.OrdinalIgnoreCase)
      || (stream.Codec.EqualsIgnoringCase(_UyvyTag) && stream.BitsPerPixel == 20);
  }

  public static BitpackedVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException($"Bitpacked requires positive dimensions; received {stream.Width}x{stream.Height}.");
    if ((stream.Width & 1) != 0)
      throw new NotSupportedException($"Bitpacked 4:2:2 requires an even width; received {stream.Width}x{stream.Height}.");

    var is10Bit = stream.BitsPerPixel is 0 or 20;
    if (!is10Bit && stream.BitsPerPixel != 16)
      throw new NotSupportedException($"Bitpacked supports 16-bit (8bpc) or 20-bit (10bpc) YUV 4:2:2; received {stream.BitsPerPixel} bpp.");

    return new(stream.Width, stream.Height, is10Bit);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var src = packet.Data.Span;
    var chromaWidth = this._width / 2;

    if (!this._is10Bit) {
      var expected8 = checked(this._width * this._height * 2);
      if (src.Length < expected8)
        throw new InvalidDataException($"Bitpacked 8-bit 4:2:2 requires {expected8} bytes; received {src.Length}.");

      var ySize = checked(this._width * this._height);
      var cSize = checked(chromaWidth * this._height);
      var planes = new byte[ySize + 2 * cSize];
      var uOff = ySize;
      var vOff = ySize + cSize;
      var si = 0;

      for (var row = 0; row < this._height; ++row) {
        var yRow = row * this._width;
        var cRow = row * chromaWidth;
        for (var col = 0; col < chromaWidth; ++col) {
          planes[uOff + cRow + col] = src[si++];
          planes[yRow + col * 2] = src[si++];
          planes[vOff + cRow + col] = src[si++];
          planes[yRow + col * 2 + 1] = src[si++];
        }
      }

      frame = new() {
        Width = this._width,
        Height = this._height,
        Format = PixelFormat.Yuv422P8,
        PixelData = planes,
      };
      return true;
    }

    var expected10 = checked(chromaWidth * 5 * this._height);
    if (src.Length < expected10)
      throw new InvalidDataException($"Bitpacked 10-bit 4:2:2 requires {expected10} bytes; received {src.Length}.");

    var yBytes = checked(this._width * this._height * 2);
    var cBytes = checked(chromaWidth * this._height * 2);
    var dst = new byte[yBytes + 2 * cBytes];
    var dstY = dst.AsSpan(0, yBytes);
    var dstU = dst.AsSpan(yBytes, cBytes);
    var dstV = dst.AsSpan(yBytes + cBytes, cBytes);

    var sOff = 0;
    for (var row = 0; row < this._height; ++row) {
      var yRow = row * this._width;
      var cRow = row * chromaWidth;
      for (var col = 0; col < chromaWidth; ++col) {
        // Five bytes hold four big-endian 10-bit samples: U(10), Y0(10), V(10), Y1(10).
        var b0 = src[sOff];
        var b1 = src[sOff + 1];
        var b2 = src[sOff + 2];
        var b3 = src[sOff + 3];
        var b4 = src[sOff + 4];
        sOff += 5;

        var u = (ushort)((b0 << 2) | (b1 >> 6));
        var y0 = (ushort)(((b1 & 0x3F) << 4) | (b2 >> 4));
        var v = (ushort)(((b2 & 0x0F) << 6) | (b3 >> 2));
        var y1 = (ushort)(((b3 & 0x03) << 8) | b4);

        BinaryPrimitives.WriteUInt16LittleEndian(dstU.Slice((cRow + col) * 2, 2), u);
        BinaryPrimitives.WriteUInt16LittleEndian(dstY.Slice((yRow + col * 2) * 2, 2), y0);
        BinaryPrimitives.WriteUInt16LittleEndian(dstV.Slice((cRow + col) * 2, 2), v);
        BinaryPrimitives.WriteUInt16LittleEndian(dstY.Slice((yRow + col * 2 + 1) * 2, 2), y1);
      }
    }

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Yuv422P10,
      PixelData = dst,
    };
    return true;
  }
}

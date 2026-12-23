using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// The 162 bytes FastCodec 1.0 appends to its BITMAPINFOHEADER: version, stream mode, the encoder's
/// input format and the four interleaved frequency tables its Huffman codes are built from.
/// </summary>
internal sealed record FastCodecStreamHeader(int Mode, uint InputCompression, int InputBitsPerPixel, ushort[][] Tables) {

  /// <summary>The bytes after the 40-byte BITMAPINFOHEADER.</summary>
  internal const int EXTRA_SIZE = 162;

  /// <summary>Mode 0: 4x4 blocks of a reversible RGB transform.</summary>
  internal const int MODE_LOSSLESS_RGB = 0;

  /// <summary>Mode 1: 8x4 blocks of YUV 4:2:2 samples.</summary>
  internal const int MODE_YUV422 = 1;

  /// <summary>The input format field of a YUV 4:2:2 stream this package writes.</summary>
  internal static readonly uint Yuy2 = CodecTag.FromCharacters("YUY2").Value;

  private static readonly uint _Rgb2 = CodecTag.FromCharacters("RGB2").Value;

  private const int _TABLE_LENGTH = 16;
  private const int _TABLE_OFFSET = 14;

  /// <summary>The tables the vendor encoder always writes: luma minimum, luma range, chroma minimum, chroma range.</summary>
  internal static readonly ushort[][] DefaultTables = [
    [100, 180, 150, 120, 90, 50, 36, 34, 32, 30, 28, 24, 18, 16, 12, 10],
    [100, 180, 150, 120, 90, 50, 36, 34, 32, 30, 28, 24, 18, 16, 12, 10],
    [130, 180, 120, 100, 90, 70, 50, 45, 40, 35, 30, 25, 20, 15, 10, 5],
    [130, 180, 120, 100, 90, 70, 50, 45, 40, 35, 30, 25, 20, 15, 10, 5],
  ];

  /// <summary>Whether the encoder was fed RGB (BI_RGB or <c>RGB2</c>) rather than a YUV FourCC.</summary>
  public bool RgbSource => this.InputCompression == 0 || this.InputCompression == _Rgb2;

  /// <summary>Reads the extra bytes of a stream's BITMAPINFOHEADER.</summary>
  public static FastCodecStreamHeader Parse(ReadOnlySpan<byte> format, string codecName) {
    if (format.Length < BitmapInfoHeader.StructSize + EXTRA_SIZE)
      throw new InvalidDataException(
        $"A {codecName} stream needs the {EXTRA_SIZE} format bytes of version 1.0 after its BITMAPINFOHEADER, which hold the "
        + $"Huffman tables; this stream has {Math.Max(0, format.Length - BitmapInfoHeader.StructSize)}. The 0.x beta "
        + "bitstreams, which do not carry them, are not supported.");

    var extra = format.Slice(BitmapInfoHeader.StructSize, EXTRA_SIZE);
    if (extra[0] < 1)
      throw new NotSupportedException($"{codecName} version {extra[0]}.{extra[1]} is not supported; only version 1.0 and later is.");

    var mode = BinaryPrimitives.ReadUInt32LittleEndian(extra[2..]);
    if (mode is not (MODE_LOSSLESS_RGB or MODE_YUV422))
      throw new InvalidDataException($"{codecName} stream mode {mode} is undefined; only 0 (lossless RGB) and 1 (YUV 4:2:2) exist.");

    var tables = new ushort[4][];
    for (var t = 0; t < 4; ++t) {
      tables[t] = new ushort[_TABLE_LENGTH];
      for (var i = 0; i < _TABLE_LENGTH; ++i)
        tables[t][i] = BinaryPrimitives.ReadUInt16LittleEndian(extra[(_TABLE_OFFSET + 2 * (4 * i + t))..]);
    }

    return new(
      (int)mode,
      BinaryPrimitives.ReadUInt32LittleEndian(extra[6..]),
      (int)BinaryPrimitives.ReadUInt32LittleEndian(extra[10..]),
      tables);
  }

  /// <summary>The 202-byte format a FastCodec encoder hands its container: BITMAPINFOHEADER and these extra bytes.</summary>
  public byte[] ToFormat(int width, int height, int bitsPerPixel, CodecTag tag) {
    var format = new byte[BitmapInfoHeader.StructSize + EXTRA_SIZE];
    new BitmapInfoHeader(
      HeaderSize: format.Length,
      Width: width,
      Height: height,
      Planes: 1,
      BitsPerPixel: (short)bitsPerPixel,
      Compression: unchecked((int)tag.Value),
      ImageSize: 0,
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0).WriteTo(format);

    var extra = format.AsSpan(BitmapInfoHeader.StructSize);
    extra[0] = 1;
    extra[1] = 0;
    BinaryPrimitives.WriteUInt32LittleEndian(extra[2..], (uint)this.Mode);
    BinaryPrimitives.WriteUInt32LittleEndian(extra[6..], this.InputCompression);
    BinaryPrimitives.WriteUInt32LittleEndian(extra[10..], (uint)this.InputBitsPerPixel);
    for (var i = 0; i < _TABLE_LENGTH; ++i)
      for (var t = 0; t < 4; ++t)
        BinaryPrimitives.WriteUInt16LittleEndian(extra[(_TABLE_OFFSET + 2 * (4 * i + t))..], this.Tables[t][i]);

    return format;
  }
}

using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Aslc;

/// <summary>The 20-byte codec header the Alparysoft encoder places at offset 0x428 of its BITMAPINFOHEADER.</summary>
internal sealed record AslcFormat(
  AslcSource Source,
  CodecTag SourceTag,
  bool Prediction,
  bool Interlace,
  bool Decorrelate,
  bool EntropyCoded,
  byte Coder,
  byte CoderParameter) {

  internal const uint SIGNATURE = 0xDEADDEAD;
  internal const int HEADER_OFFSET = 0x428;
  internal const int HEADER_SIZE = 20;
  internal const int FORMAT_SIZE = HEADER_OFFSET + HEADER_SIZE;
  internal const byte CODER_LZW = 0;
  internal const byte CODER_HUFFMAN = 3;
  internal const uint VERSION = 3;

  private static readonly CodecTag _Rgby = CodecTag.FromCharacters("RGBY");
  private static readonly CodecTag _Rgba = CodecTag.FromCharacters("RGBa");
  private static readonly CodecTag _Rgb8 = CodecTag.FromCharacters("RGB8");
  private static readonly CodecTag _Yuy2 = CodecTag.FromCharacters("YUY2");
  private static readonly CodecTag _Yuyv = CodecTag.FromCharacters("YUYV");
  private static readonly CodecTag _Uyvy = CodecTag.FromCharacters("UYVY");
  private static readonly CodecTag _Yvyu = CodecTag.FromCharacters("YVYU");
  private static readonly CodecTag _Yv12 = CodecTag.FromCharacters("YV12");
  private static readonly CodecTag _I420 = CodecTag.FromCharacters("I420");

  /// <summary>The configuration the vendor encoder writes by default ("real-time").</summary>
  internal static AslcFormat RealTimeRgb24 { get; } = From(new());

  /// <summary>Reads the header from codec private data that is either the whole BITMAPINFOHEADER or only the bytes after its first 40.</summary>
  internal static AslcFormat Parse(ReadOnlySpan<byte> privateData, int streamIndex) {
    ReadOnlySpan<byte> header;
    if (privateData.Length >= FORMAT_SIZE)
      header = privateData.Slice(HEADER_OFFSET, HEADER_SIZE);
    else if (privateData.Length >= HEADER_OFFSET - 40 + HEADER_SIZE)
      header = privateData.Slice(HEADER_OFFSET - 40, HEADER_SIZE);
    else
      throw new InvalidDataException(
        $"Video stream {streamIndex} carries {privateData.Length} byte(s) of ASLC format data; the codec header lies at offset 0x428 of its 1084-byte BITMAPINFOHEADER.");

    if (BinaryPrimitives.ReadUInt32LittleEndian(header) != SIGNATURE)
      throw new InvalidDataException($"Video stream {streamIndex} lacks the ASLC codec header signature 0xDEADDEAD.");
    var version = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
    if (version >= 4)
      throw new NotSupportedException($"ASLC codec header version {version} is newer than the versions 0 to 3 the codec reads.");

    var tag = new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(header[8..]));
    var options = header[12];
    var prediction = (options & 1) != 0;
    var interlace = (options & 2) != 0;
    var decorrelate = (options & 4) != 0;
    if (header[13] != 0)
      throw new NotSupportedException($"ASLC prediction algorithm {header[13]} is not the median predictor, the only one the codec defines.");
    var entropy = (header[14] & 1) != 0;
    var coder = header[15];
    var parameter = header[16];
    if (entropy && coder is not (CODER_LZW or CODER_HUFFMAN))
      throw new NotSupportedException($"ASLC entropy coder {coder} is neither LZW (0) nor Huffman (3).");
    if (entropy && coder == CODER_LZW && parameter is not (1 or 2))
      throw new NotSupportedException($"ASLC LZW parameter {parameter} names no code width limit; 1 (12 bits) and 2 (16 bits) exist.");

    AslcSource source;
    if (tag == _Rgby)
      source = AslcSource.Rgb24;
    else if (tag == _Rgba)
      source = AslcSource.Rgb32;
    else if (tag == _Rgb8)
      source = AslcSource.Grey;
    else if (tag == _Yuy2 || tag == _Yuyv)
      source = AslcSource.Yuy2;
    else if (tag == _Uyvy)
      source = AslcSource.Uyvy;
    else if (tag == _Yvyu)
      source = AslcSource.Yvyu;
    else if (tag == _Yv12)
      source = AslcSource.Yv12;
    else if (tag == _I420)
      source = AslcSource.I420;
    else
      throw new NotSupportedException($"ASLC source format '{tag}' is none of the nine the codec defines.");

    if (interlace && source == AslcSource.Grey)
      throw new NotSupportedException("ASLC greyscale with interlace correction makes the vendor decoder fault; it is refused.");

    return new(source, tag, prediction, interlace, decorrelate, entropy, coder, parameter);
  }

  /// <summary>Checks the picture geometry the codec itself accepts: a width that is a multiple of 8 and an even height.</summary>
  internal static void RequireGeometry(int width, int height, int streamIndex) {
    if (width <= 0 || height <= 0 || width > 32768 || height > 32768)
      throw new InvalidDataException($"Video stream {streamIndex} states an invalid ASLC picture size of {width}x{height}.");
    if ((width & 7) != 0 || (height & 1) != 0)
      throw new NotSupportedException(
        $"Video stream {streamIndex} is {width}x{height}; the ASLC codec handles only widths that are a multiple of 8 and even heights.");
  }

  /// <summary>Plane sizes in coding order. A greyscale source has one plane and two empty ones; the empty planes
  /// take no bytes when stored raw, but an entropy-coded frame still carries an (empty) record for each.</summary>
  internal (int Width, int Height)[] Planes(int width, int height) => this.Source switch {
    AslcSource.Grey => [(width, height), (0, 0), (0, 0)],
    AslcSource.Yuy2 or AslcSource.Uyvy or AslcSource.Yvyu => [(width, height), (width / 2, height), (width / 2, height)],
    AslcSource.Yv12 or AslcSource.I420 => [(width, height), (width / 2, height / 2), (width / 2, height / 2)],
    _ => [(width, height), (width, height), (width, height)],
  };

  /// <summary>Whether the second coded plane is V. YVYU and YV12 store V before U in memory; for UYVY the vendor
  /// decoder writes the second plane to the V position, although the vendor encoder fills it from U.</summary>
  internal bool VFirst => this.Source is AslcSource.Yvyu or AslcSource.Yv12 or AslcSource.Uyvy;

  /// <summary>True for the RGB sources, where decorrelation applies.</summary>
  internal bool IsRgb => this.Source is AslcSource.Rgb24 or AslcSource.Rgb32;

  /// <summary>
  /// The coded row that holds row <paramref name="row"/> of plane <paramref name="plane"/> (<paramref name="height"/> rows,
  /// counted in memory order: bottom-up for RGB and grey, top-down for YUV), as the vendor decoder maps them.
  /// </summary>
  /// <remarks>
  /// Interlace correction codes one field in each half of a plane. For RGB and the packed 4:2:2 sources the even rows
  /// go to the second half; for the 4:2:0 sources the odd luma rows go to the second half and the chroma planes are
  /// not reordered at all.
  /// </remarks>
  internal int PlaneRow(int row, int height, int plane) {
    if (!this.Interlace)
      return row;
    if (this.Source is AslcSource.Yv12 or AslcSource.I420)
      return plane != 0 ? row : (row & 1) != 0 ? height / 2 + row / 2 : row / 2;
    return (row & 1) == 0 ? height / 2 + row / 2 : row / 2;
  }

  /// <summary>The header for an encoder configuration.</summary>
  internal static AslcFormat From(AslcEncoderOptions options) {
    var tag = options.Source switch {
      AslcSource.Rgb24 => _Rgby,
      AslcSource.Rgb32 => _Rgba,
      AslcSource.Grey => _Rgb8,
      AslcSource.Yuy2 => _Yuy2,
      AslcSource.Uyvy => _Uyvy,
      AslcSource.Yvyu => _Yvyu,
      AslcSource.Yv12 => _Yv12,
      AslcSource.I420 => _I420,
      _ => throw new ArgumentOutOfRangeException(nameof(options), options.Source, "Unknown ASLC source layout."),
    };
    var (entropy, coder, parameter) = options.Coder switch {
      AslcEntropyCoder.None => (false, CODER_HUFFMAN, (byte)1),
      AslcEntropyCoder.Lzw12 => (true, CODER_LZW, (byte)1),
      AslcEntropyCoder.Lzw16 => (true, CODER_LZW, (byte)2),
      AslcEntropyCoder.Huffman => (true, CODER_HUFFMAN, (byte)1),
      _ => throw new ArgumentOutOfRangeException(nameof(options), options.Coder, "Unknown ASLC entropy coder."),
    };
    return new(options.Source, tag, options.Prediction, options.Interlace, options.Decorrelation, entropy, coder, parameter);
  }

  /// <summary>Writes the 1084-byte BITMAPINFOHEADER with the codec header.</summary>
  internal byte[] WriteBitmapInfo(int width, int height, int bitsPerPixel) {
    var data = new byte[FORMAT_SIZE];
    BinaryPrimitives.WriteUInt32LittleEndian(data, FORMAT_SIZE);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), width);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), height);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), (ushort)bitsPerPixel);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), CodecTag.FromCharacters("ASLC").Value);
    var header = data.AsSpan(HEADER_OFFSET);
    BinaryPrimitives.WriteUInt32LittleEndian(header, SIGNATURE);
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], VERSION);
    BinaryPrimitives.WriteUInt32LittleEndian(header[8..], this.SourceTag.Value);
    header[12] = (byte)((this.Prediction ? 1 : 0) | (this.Interlace ? 2 : 0) | (this.Decorrelate ? 4 : 0));
    header[14] = (byte)(this.EntropyCoded ? 1 : 0);
    header[15] = this.Coder;
    header[16] = this.CoderParameter;
    return data;
  }
}

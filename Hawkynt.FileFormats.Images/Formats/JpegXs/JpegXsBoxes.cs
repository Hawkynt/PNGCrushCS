using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.JpegXs;

/// <summary>The box structure of a <c>.jxs</c> file (ISO/IEC 21122-3).</summary>
internal sealed class JpegXsBoxes {

  /// <summary>The signature box, which starts every file.</summary>
  public static ReadOnlySpan<byte> Signature => [0, 0, 0, 12, (byte)'J', (byte)'X', (byte)'S', (byte)' ', 0x0D, 0x0A, 0x87, 0x0A];

  /// <summary>The UUID under which JPEG 2000 and MP4 family files carry an XMP packet.</summary>
  private static ReadOnlySpan<byte> _XmpUuid => [0xBE, 0x7A, 0xCF, 0xCB, 0x97, 0xA9, 0x42, 0xE8, 0x9C, 0x71, 0x99, 0x94, 0x91, 0xE3, 0xAF, 0xAC];

  private static ReadOnlySpan<byte> _ExifPrefix => "Exif\0\0"u8;

  private const int _CompressionType = 12, _MethodCodePoints = 5, _ChannelOpacity = 1, _ChannelPremultiplied = 2;

  // Sampling structures of the video information box that name R, G, B.
  private const int _SamplingRgb = 2, _SamplingRgbAuxiliary = 6;

  /// <summary>Offset and length of the codestream within the file.</summary>
  public (int Start, int Length) Codestream { get; private set; } = (-1, 0);

  public int Width { get; private set; }
  public int Height { get; private set; }
  public (int Primaries, int Transfer, int Matrix, bool FullRange)? CodePoints { get; private set; }

  /// <summary>Whether the video information box says that the components are R, G, B.</summary>
  public bool NamesRgb { get; private set; }

  /// <summary>Whether the colours have been multiplied by the fourth component.</summary>
  public bool Premultiplied { get; private set; }
  public byte[]? Exif { get; private set; }
  public byte[]? Xmp { get; private set; }

  /// <summary>Boxes with no meaning to a reader of pictures, to be written back as they are.</summary>
  public List<(string Type, byte[] Data)> Others { get; } = [];

  public static bool Match(ReadOnlySpan<byte> data) => data.StartsWith(Signature);

  /// <summary>Reads the boxes up to the end of the file or, in a partial file, up to what is there.</summary>
  /// <param name="data">The file from its signature box on.</param>
  /// <param name="partial">Whether the data may be only the beginning of a file.</param>
  public static JpegXsBoxes Parse(ReadOnlySpan<byte> data, bool partial = false) {
    if (!Match(data))
      throw new InvalidDataException("Not a JPEG XS file: the signature box is missing.");

    var result = new JpegXsBoxes();
    result._Walk(data, Signature.Length, data.Length, partial, true);
    if (!partial && result.Codestream.Start < 0)
      throw new InvalidDataException("A JPEG XS file has no codestream box.");
    return result;
  }

  private void _Walk(ReadOnlySpan<byte> data, int at, int end, bool partial, bool top) {
    while (at < end) {
      if (end - at < 8) {
        if (partial)
          return;
        throw new InvalidDataException("A JPEG XS box header is cut off.");
      }

      long length = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
      var type = Encoding.Latin1.GetString(data.Slice(at + 4, 4));
      var start = at + 8;
      switch (length) {
        case 0 when top:
          length = end - at;
          break;
        case 1 when end - at >= 16:
          length = (long)Math.Min(long.MaxValue, BinaryPrimitives.ReadUInt64BigEndian(data[(at + 8)..]));
          start += 8;
          break;
      }

      if (length < start - at)
        throw new InvalidDataException($"The JPEG XS box '{type}' states a length of {length}.");
      var cut = length > end - at;
      if (cut && !partial)
        throw new InvalidDataException($"The JPEG XS box '{type}' runs past the end of its container.");

      var stop = cut ? end : at + (int)length;
      if (type == "jp2c" && this.Codestream.Start < 0)
        this.Codestream = (start, stop - start);
      if (cut)
        return;

      this._Take(type, data, start, stop, top);
      at = stop;
    }
  }

  private void _Take(string type, ReadOnlySpan<byte> data, int start, int stop, bool top) {
    var body = data[start..stop];
    switch (type) {
      case "ftyp" when top:
        for (var i = 8; i + 4 <= body.Length; i += 4)
          if (body.Slice(i, 4).SequenceEqual("jxs "u8))
            return;
        throw new InvalidDataException("The file type box does not name JPEG XS as a compatible brand.");
      case "jp2h" or "jxsh" or "jpvs" when top:
        this._Walk(data, start, stop, false, false);
        break;
      case "ihdr" when !top:
        if (body.Length != 14 || body[11] != _CompressionType)
          throw new InvalidDataException("The image header box is not that of a JPEG XS file.");
        this.Height = (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32BigEndian(body));
        this.Width = (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32BigEndian(body[4..]));
        break;
      case "colr" when body.Length >= 10 && body[0] == _MethodCodePoints && this.CodePoints == null:
        this.CodePoints = (BinaryPrimitives.ReadUInt16BigEndian(body[3..]), BinaryPrimitives.ReadUInt16BigEndian(body[5..]),
          BinaryPrimitives.ReadUInt16BigEndian(body[7..]), (body[9] & 0x80) != 0);
        break;
      case "cdef":
        for (var i = 2; i + 6 <= body.Length; i += 6)
          this.Premultiplied |= body[i + 1] == 3 && BinaryPrimitives.ReadUInt16BigEndian(body[(i + 2)..]) == _ChannelPremultiplied;
        break;
      case "jpvi" when body.Length == 14 && (body[8] & 0x80) != 0:
        this.NamesRgb = (body[9] & 15) is _SamplingRgb or _SamplingRgbAuxiliary;
        break;
      case "exif" or "Exif" when this.Exif == null:
        this.Exif = _Tiff(body);
        break;
      case "uuid" when body.StartsWith(_XmpUuid) && this.Xmp == null:
        this.Xmp = body[16..].ToArray();
        break;
      case "uuid" or "xml " or "jp2i" when top:
        this.Others.Add((type, body.ToArray()));
        break;
    }
  }

  /// <summary>Finds the TIFF header of an Exif payload, which some writers put behind a prefix.</summary>
  private static byte[] _Tiff(ReadOnlySpan<byte> body) {
    if (body.StartsWith(_ExifPrefix))
      body = body[_ExifPrefix.Length..];
    else if (body.Length > 8 && !_IsTiff(body) && _IsTiff(body[4..]))
      body = body[4..];
    return body.ToArray();
  }

  private static bool _IsTiff(ReadOnlySpan<byte> data) => data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8);

  /// <summary>Puts a codestream into a file.</summary>
  public static byte[] Write(byte[] codestream, JpegXsFile file) {
    using var stream = new MemoryStream(codestream.Length + 512);
    stream.Write(Signature);
    _Box(stream, "ftyp", [.. "jxs "u8, 0, 0, 0, 0, .. "jxs "u8]);

    var header = new MemoryStream();
    var size = new byte[14];
    BinaryPrimitives.WriteUInt32BigEndian(size, (uint)file.Height);
    BinaryPrimitives.WriteUInt32BigEndian(size.AsSpan(4), (uint)file.Width);
    size[9] = (byte)file.Components.Length;
    size[10] = (byte)(file.Components[0].BitDepth - 1);
    foreach (var component in file.Components)
      if (component.BitDepth != file.Components[0].BitDepth)
        size[10] = 0xFF;
    size[11] = _CompressionType;
    size[12] = (byte)(file.ColorInfo == null ? 1 : 0);
    _Box(header, "ihdr", size);

    var (primaries, transfer, matrix, full) = _CodePoints(file);
    _Box(header, "colr", [_MethodCodePoints, 0, 0, 0, (byte)primaries, 0, (byte)transfer, 0, (byte)matrix, (byte)(full ? 0x80 : 0)]);
    if (file.HasAlpha)
      _Box(header, "cdef", [0, 4, 0, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0, 2, 0, 2, 0, 0, 0, 3, 0, 3, 0, (byte)(file.IsPremultiplied ? _ChannelPremultiplied : _ChannelOpacity), 0, 0]);
    if (file.Exif is { } exif)
      _Box(header, "exif", exif);
    _Box(stream, "jp2h", header.ToArray());
    if (file.Xmp is { } xmp)
      _Box(stream, "uuid", [.. _XmpUuid, .. xmp]);
    foreach (var (type, data) in file.OtherBoxes ?? [])
      _Box(stream, type, data);
    _Box(stream, "jp2c", codestream);
    return stream.ToArray();
  }

  private static void _Box(Stream stream, string type, ReadOnlySpan<byte> body) {
    Span<byte> header = stackalloc byte[8];
    BinaryPrimitives.WriteUInt32BigEndian(header, checked((uint)(body.Length + 8)));
    Encoding.Latin1.GetBytes(type, header[4..]);
    stream.Write(header);
    stream.Write(body);
  }

  /// <summary>The H.273 code points of a picture's colour description, 2 where it says nothing.</summary>
  private static (int Primaries, int Transfer, int Matrix, bool FullRange) _CodePoints(JpegXsFile file) {
    var info = file.ColorInfo ?? new RawImageColorInfo();
    var primaries = info.Primaries switch {
      RawColorPrimaries.Bt709 => 1,
      RawColorPrimaries.Bt470M => 4,
      RawColorPrimaries.Bt470Bg => 5,
      RawColorPrimaries.Smpte170M => 6,
      RawColorPrimaries.Smpte240M => 7,
      RawColorPrimaries.Film => 8,
      RawColorPrimaries.Bt2020 => 9,
      RawColorPrimaries.DciP3 => 11,
      RawColorPrimaries.DisplayP3 => 12,
      _ => 2,
    };
    var transfer = info.Transfer switch {
      RawTransferCharacteristic.Bt709 => 1,
      RawTransferCharacteristic.Gamma22 => 4,
      RawTransferCharacteristic.Gamma28 => 5,
      RawTransferCharacteristic.Smpte240M => 7,
      RawTransferCharacteristic.Linear => 8,
      RawTransferCharacteristic.Log100 => 9,
      RawTransferCharacteristic.Log316 => 10,
      RawTransferCharacteristic.Iec61966_2_4 => 11,
      RawTransferCharacteristic.Bt1361 => 12,
      RawTransferCharacteristic.Srgb => 13,
      RawTransferCharacteristic.Smpte2084 => 16,
      RawTransferCharacteristic.Smpte428 => 17,
      RawTransferCharacteristic.HybridLogGamma => 18,
      _ => 2,
    };
    var matrix = file.ColorModel != JpegXsColorModel.YCbCr ? 0 : info.Matrix switch {
      RawMatrixCoefficients.Fcc => 4,
      RawMatrixCoefficients.Bt601 => 6,
      RawMatrixCoefficients.Smpte240M => 7,
      RawMatrixCoefficients.YCgCo => 8,
      RawMatrixCoefficients.Bt2020NonConstantLuminance => 9,
      RawMatrixCoefficients.Bt2020ConstantLuminance => 10,
      _ => 1,
    };
    return (primaries, transfer, matrix, info.Range != RawColorRange.Limited);
  }
}

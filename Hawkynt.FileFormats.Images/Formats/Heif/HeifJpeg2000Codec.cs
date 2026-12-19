using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg2000;

namespace FileFormat.Heif;

/// <summary>JPEG 2000 image items in HEIF: ISO/IEC 15444-16 (<c>j2k1</c> items, <c>j2kH</c> property, brand <c>j2ki</c>).</summary>
/// <remarks>
/// The item's payload is a bare JPEG 2000 codestream — Part 1, or Part 15 high-throughput when its
/// SIZ carries the CAP bit — and is handed whole to the JPEG 2000 codec this library already has.
/// What a JP2 file would say in its <c>jp2h</c> header, the <c>j2kH</c> property says instead: here
/// only its <c>cdef</c> child changes the picture, by naming which component is red, green, blue or
/// opacity. A <c>pclr</c> palette child is refused by name. The layout follows libheif's
/// <c>jpeg2000_boxes.cc</c> (LGPL-3.0), which mirrors the JP2 boxes of ISO/IEC 15444-1 Annex I.
/// </remarks>
internal static class HeifJpeg2000Codec {

  internal const string ItemType = "j2k1";
  internal const string HeaderProperty = "j2kH";
  internal const string Brand = "j2ki";

  private const int _SIZ_FIXED_BYTES = 42;

  internal static RawImage Decode(byte[] codestream, byte[]? j2kH, int width, int height, RawImageColorInfo? colour) {
    if (codestream.Length < _SIZ_FIXED_BYTES || codestream[0] != 0xFF || codestream[1] != 0x4F
        || codestream[2] != 0xFF || codestream[3] != 0x51)
      throw new InvalidDataException("HEIF: the j2k1 item does not start with a JPEG 2000 SOC and SIZ marker.");

    // SIZ directly follows SOC (ISO/IEC 15444-1 A.5): refuse a codestream whose grid disagrees with
    // ispe before the codec allocates for it.
    var span = codestream.AsSpan();
    var x1 = BinaryPrimitives.ReadUInt32BigEndian(span[8..]);
    var y1 = BinaryPrimitives.ReadUInt32BigEndian(span[12..]);
    var x0 = BinaryPrimitives.ReadUInt32BigEndian(span[16..]);
    var y0 = BinaryPrimitives.ReadUInt32BigEndian(span[20..]);
    var codedWidth = (long)x1 - x0;
    var codedHeight = (long)y1 - y0;
    if (width > 0 && height > 0 && (codedWidth != width || codedHeight != height))
      throw new InvalidDataException(
        $"HEIF: the j2k1 item's ispe states {width}x{height}, but its codestream describes {codedWidth}x{codedHeight}.");

    _RefuseUnsupportedHeaderBoxes(j2kH);
    var decoded = Jpeg2000Reader.AllComponents(codestream);
    var components = decoded.ComponentCount;
    var count = decoded.Width * decoded.Height;
    var pixels = new byte[checked(count * 3)];

    if (components < 3) {
      for (var i = 0; i < count; ++i)
        pixels[i * 3] = pixels[i * 3 + 1] = pixels[i * 3 + 2] = decoded.PixelData[i * components];
      return new() { Width = decoded.Width, Height = decoded.Height, Format = PixelFormat.Rgb24, PixelData = pixels };
    }

    // libheif, which writes and reads these items, takes the first three components as Y, Cb and Cr
    // and converts them with the item's colr nclx; its lossless files say matrix 0 (identity), so
    // the components are G, B and R. cdef is written but not consulted, so it is not here either.
    var info = colour ?? RawImageColorInfo.FromCodePoints(2, 2, 6, true);
    if (info.Matrix == RawMatrixCoefficients.Identity) {
      for (var i = 0; i < count; ++i) {
        pixels[i * 3] = decoded.PixelData[i * components + 2];
        pixels[i * 3 + 1] = decoded.PixelData[i * components];
        pixels[i * 3 + 2] = decoded.PixelData[i * components + 1];
      }
      return new() { Width = decoded.Width, Height = decoded.Height, Format = PixelFormat.Rgb24, PixelData = pixels };
    }

    var y = new byte[count];
    var cb = new byte[count];
    var cr = new byte[count];
    for (var i = 0; i < count; ++i) {
      y[i] = decoded.PixelData[i * components];
      cb[i] = decoded.PixelData[i * components + 1];
      cr[i] = decoded.PixelData[i * components + 2];
    }
    var yuv = RawImageFactory.FromYuv444P8(decoded.Width, decoded.Height, y, decoded.Width, cb, cr, decoded.Width, colorInfo: info);
    return FastRawImageConverter.Convert(yuv, PixelFormat.Rgb24);
  }

  /// <summary>Which codestream components carry the first three colour channels.</summary>
  private static void _RefuseUnsupportedHeaderBoxes(byte[]? j2kH) {
    if (j2kH == null)
      return;

    var at = 0;
    while (at + 8 <= j2kH.Length) {
      var size = BinaryPrimitives.ReadUInt32BigEndian(j2kH.AsSpan(at));
      var type = System.Text.Encoding.ASCII.GetString(j2kH, at + 4, 4);
      if (size < 8 || size > (uint)(j2kH.Length - at))
        throw new InvalidDataException($"HEIF: the j2kH child box '{type}' states an impossible size.");
      if (type == "pclr")
        throw new NotSupportedException("HEIF: palettised JPEG 2000 items (j2kH/pclr) are not implemented.");
      at += (int)size;
    }
  }

  /// <summary>Codes an Rgb24 image as a lossless Part 1 codestream and the <c>j2kH</c> property describing it.</summary>
  /// <summary>
  /// A lossless 5/3 codestream whose components are G, B and R, with an nclx colr saying matrix 0,
  /// which is how libheif writes lossless RGB and the only layout its reader turns back into RGB.
  /// </summary>
  internal static (byte[] Codestream, byte[] J2kH, byte[] Colr) Encode(RawImage image) {
    var source = image.EnsureFormat(PixelFormat.Rgb24);
    var gbr = new byte[source.PixelData.Length];
    for (var i = 0; i + 2 < gbr.Length; i += 3) {
      gbr[i] = source.PixelData[i + 1];
      gbr[i + 1] = source.PixelData[i + 2];
      gbr[i + 2] = source.PixelData[i];
    }
    var file = Jpeg2000File.FromRawImage(new RawImage { Width = source.Width, Height = source.Height, Format = PixelFormat.Rgb24, PixelData = gbr }) with { DecompositionLevels = 5 };
    var codestream = Jpeg2000Writer.ToCodestreamBytes(file);

    // nclx: BT.709 primaries, sRGB transfer, identity matrix, full range.
    var colr = new byte[11];
    "nclx"u8.CopyTo(colr);
    BinaryPrimitives.WriteUInt16BigEndian(colr.AsSpan(4), 1);
    BinaryPrimitives.WriteUInt16BigEndian(colr.AsSpan(6), 13);
    BinaryPrimitives.WriteUInt16BigEndian(colr.AsSpan(8), 0);
    colr[10] = 0x80;
    return (codestream, [], IsoBmffBox.WriteBox("colr", colr));
  }
}

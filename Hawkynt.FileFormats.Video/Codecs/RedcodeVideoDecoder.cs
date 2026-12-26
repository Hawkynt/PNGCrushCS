using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg2000.Codec;

namespace FileFormat.Codecs;

/// <summary>The four component planes of a RED ONE (RED1) REDCODE picture, as its JPEG 2000 codestream codes them.</summary>
/// <param name="Width">Width of each plane: half the sensor's.</param>
/// <param name="Height">Height of each plane: half the sensor's.</param>
/// <param name="Planes">Four planes of twelve-bit samples in raster order: first green, blue difference, red difference, second green.</param>
public sealed record RedcodeComponents(int Width, int Height, ushort[][] Planes);

/// <summary>Decodes RED ONE generation REDCODE RAW (the JPEG 2000 wavelet generation) to a Bayer mosaic.</summary>
/// <remarks>
/// A RED1 REDV packet is a complete JP2 file: four unsigned twelve-bit components at half the
/// sensor's resolution, irreversible 9/7, no component transform. The codestream stage is plain
/// JPEG 2000 Part 1 and decodes through this repository's decoder; <see cref="TryDecodeComponents"/>
/// returns those planes, which OpenJPEG and FFmpeg reproduce within one level.
/// <para/>
/// What the four planes mean is not published. Read as libredcode reads them (rung 2, its GPL
/// code used only as a description): the first and last are the two greens of each 2x2 sensor
/// cell, on its main diagonal, and the middle two are the blue and red differences against green,
/// halved and offset to 2048. <see cref="TryDecode"/> rebuilds the cell from that reading as a
/// GRBG mosaic — red beside the first green, blue below it, against the cell's mean green. Which of
/// the two off-diagonal sites holds red, and the sensor's black level and transfer curve, are not
/// established: the samples are the coded twelve-bit values, not linear light, and the mosaic is
/// labelled experimental in its metadata. Packets of later cameras (RED2 files, DRAGON onward, and
/// the DCT generation from KOMODO on) are not JPEG 2000 and are refused by name.
/// </remarks>
public sealed class RedcodeVideoDecoder : IVideoCodecDecoder<RedcodeVideoDecoder> {

  private static readonly CodecTag _codec = CodecTag.FromCharacters("REDV");
  // RED ONE sensors reach 4.5K, planes of 2240x1152; the bound keeps a damaged SIZ from allocating more.
  private const int _MAXIMUM_AXIS = 4096;
  private const long _MAXIMUM_PIXELS = 4L << 20;
  private const int _COMPONENTS = 4;
  private const int _PRECISION = 12;
  private const int _MIDPOINT = 1 << (_PRECISION - 1);
  private const int _MAXIMUM = (1 << _PRECISION) - 1;

  public static string CodecName => "REDCODE RAW";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.Equals(_codec);
  }

  public static RedcodeVideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("REDCODE RAW requires an R3D REDV video stream.");
    return new();
  }

  private RedcodeVideoDecoder() { }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    if (!this.TryDecodeComponents(packet, out var components))
      return false;

    var width = components.Width * 2;
    var height = components.Height * 2;
    var pixels = new byte[width * height * 2];
    var planes = components.Planes;
    for (var y = 0; y < components.Height; ++y)
      for (var x = 0; x < components.Width; ++x) {
        var i = y * components.Width + x;
        var first = planes[0][i];
        var second = planes[3][i];
        var green = (first + second + 1) >> 1;
        var blue = Math.Clamp(green + 2 * (planes[1][i] - _MIDPOINT), 0, _MAXIMUM);
        var red = Math.Clamp(green + 2 * (planes[2][i] - _MIDPOINT), 0, _MAXIMUM);
        var top = 2 * ((2 * y) * width + 2 * x);
        var bottom = top + 2 * width;
        BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(top), first);
        BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(top + 2), (ushort)red);
        BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(bottom), (ushort)blue);
        BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(bottom + 2), second);
      }

    frame = new() {
      Width = width, Height = height, Format = PixelFormat.Cfa16,
      CfaInfo = new(RawCfaPattern.Grbg, _PRECISION), PixelData = pixels,
      Metadata = new() {
        TextEntries = [new("REDCODE Reconstruction", "experimental: libredcode component reading, coded (non-linear) twelve-bit values")],
      },
    };
    return true;
  }

  /// <summary>Decodes the packet's JPEG 2000 codestream to its four twelve-bit component planes.</summary>
  public bool TryDecodeComponents(CodedPacket packet, out RedcodeComponents components) {
    components = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      return false;

    var codestream = _Codestream(data, out var stated);
    _ValidateSiz(codestream, stated);
    Jp2DecodedImage decoded;
    try {
      decoded = Jp2CodestreamDecoder.Decode(codestream.ToArray(), 0, codestream.Length);
    } catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException or InvalidOperationException) {
      throw new InvalidDataException("Malformed REDCODE JPEG 2000 codestream.", e);
    }

    var width = decoded.Width;
    var height = decoded.Height;
    var planes = new ushort[_COMPONENTS][];
    for (var c = 0; c < _COMPONENTS; ++c) {
      if (decoded.PlaneWidths[c] != width || decoded.PlaneHeights[c] != height)
        throw new InvalidDataException("REDCODE component planes differ in size.");
      var source = decoded.Planes[c];
      var plane = planes[c] = new ushort[width * height];
      for (var i = 0; i < plane.Length; ++i)
        plane[i] = (ushort)Math.Clamp(source[i] + _MIDPOINT, 0, _MAXIMUM);
    }

    components = new(width, height, planes);
    return true;
  }

  // A RED1 packet is a JP2 file: signature, ftyp, jp2h (ihdr, colr), RED's uuid, then jp2c, whose
  // length is often zero (to the end). The REDV atom pads the packet with zeros after EOC.
  private static ReadOnlySpan<byte> _Codestream(ReadOnlySpan<byte> data, out (int Width, int Height)? stated) {
    stated = null;
    ReadOnlySpan<byte> signature = [0, 0, 0, 12, 0x6a, 0x50, 0x20, 0x20, 13, 10, 0x87, 10];
    if (!data.StartsWith(signature))
      throw new NotSupportedException(
        "REDCODE packet is not a JP2 file: only the RED ONE (RED1) wavelet generation is decoded; later REDCODE is not published.");

    while (!data.IsEmpty) {
      var length = _BoxLength(data, out var header);
      var type = data.Slice(4, 4);
      var body = data[header..length];
      if (type.SequenceEqual("jp2h"u8))
        stated = _ImageHeader(body);
      else if (type.SequenceEqual("jp2c"u8)) {
        if (stated == null)
          throw new InvalidDataException("REDCODE JP2 packet has no image header before its codestream.");
        while (body.Length > 2 && body[^1] == 0)
          body = body[..^1];
        return body;
      }
      data = data[length..];
    }
    throw new InvalidDataException("REDCODE JP2 packet has no codestream.");
  }

  private static (int Width, int Height) _ImageHeader(ReadOnlySpan<byte> data) {
    while (!data.IsEmpty) {
      var length = _BoxLength(data, out var header);
      if (data.Slice(4, 4).SequenceEqual("ihdr"u8)) {
        var body = data[header..length];
        if (body.Length != 14)
          throw new InvalidDataException("Invalid REDCODE JP2 image header.");
        if (BinaryPrimitives.ReadUInt16BigEndian(body[8..]) != _COMPONENTS || body[10] != _PRECISION - 1)
          throw new NotSupportedException("REDCODE JP2 packets carry four unsigned twelve-bit components.");
        return ((int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(body[4..]), int.MaxValue),
          (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(body), int.MaxValue));
      }
      data = data[length..];
    }
    throw new InvalidDataException("REDCODE JP2 header has no image header.");
  }

  private static int _BoxLength(ReadOnlySpan<byte> data, out int header) {
    if (data.Length < 8)
      throw new InvalidDataException("Truncated REDCODE JP2 box.");
    var length = (ulong)BinaryPrimitives.ReadUInt32BigEndian(data);
    header = 8;
    if (length == 1) {
      if (data.Length < 16)
        throw new InvalidDataException("Truncated REDCODE JP2 extended box.");
      length = BinaryPrimitives.ReadUInt64BigEndian(data[8..]);
      header = 16;
    } else if (length == 0)
      length = (ulong)data.Length;
    if (length < (ulong)header || length > (ulong)data.Length)
      throw new InvalidDataException("Invalid REDCODE JP2 box length.");
    return (int)length;
  }

  // Bound the geometry the codestream claims before the JPEG 2000 decoder allocates for it.
  private static void _ValidateSiz(ReadOnlySpan<byte> data, (int Width, int Height)? stated) {
    if (data.Length < 4 + 38 + 3 * _COMPONENTS || BinaryPrimitives.ReadUInt32BigEndian(data) != 0xff4fff51
        || BinaryPrimitives.ReadUInt16BigEndian(data[^2..]) != 0xffd9)
      throw new InvalidDataException("REDCODE requires a complete JPEG 2000 codestream with SIZ and EOC.");
    var length = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
    var count = BinaryPrimitives.ReadUInt16BigEndian(data[40..]);
    if (count != _COMPONENTS || length != 38 + 3 * count)
      throw new NotSupportedException("REDCODE codestreams carry exactly four components.");
    var width = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    var height = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
    var tileWidth = BinaryPrimitives.ReadUInt32BigEndian(data[24..]);
    var tileHeight = BinaryPrimitives.ReadUInt32BigEndian(data[28..]);
    if (width == 0 || height == 0 || tileWidth == 0 || tileHeight == 0)
      throw new InvalidDataException("REDCODE JPEG 2000 geometry is empty.");
    if (BinaryPrimitives.ReadUInt64BigEndian(data[16..]) != 0 || BinaryPrimitives.ReadUInt64BigEndian(data[32..]) != 0)
      throw new NotSupportedException("REDCODE JPEG 2000 image and tile origins are zero.");
    if (width > _MAXIMUM_AXIS || height > _MAXIMUM_AXIS || (long)width * height > _MAXIMUM_PIXELS
        || ((width + tileWidth - 1) / tileWidth) * (ulong)((height + tileHeight - 1) / tileHeight) > 4096)
      throw new NotSupportedException("REDCODE JPEG 2000 geometry exceeds the bounded frame profile.");
    if (stated is { } size && (size.Width != width || size.Height != height))
      throw new InvalidDataException("REDCODE JP2 image header disagrees with the codestream.");
    for (var c = 0; c < count; ++c)
      if (data[42 + 3 * c] != _PRECISION - 1 || data[43 + 3 * c] != 1 || data[44 + 3 * c] != 1)
        throw new NotSupportedException("REDCODE components are unsigned twelve-bit at full plane resolution.");
  }
}

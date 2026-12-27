using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Codecs.Cscd;
using FileFormat.Core;
using FileFormat.Pict;

namespace FileFormat.Liff;

/// <summary>Reads Openlab LIFF files, versions 2 and 5; see SPEC.md.</summary>
public static class LiffReader {

  internal const int HeaderSize = 20;
  internal const int ImageBodySize = 298;
  internal const int NameFieldSize = 256;
  internal const ushort ImageTag1 = 67;
  internal const ushort ImageTag2 = 68;
  internal const ushort CalibrationTag = 69;
  internal const ushort LastTag = 76;
  internal static ReadOnlySpan<byte> Magic => [0x00, 0x00, 0xFF, 0xFF, (byte)'i', (byte)'m', (byte)'p', (byte)'r'];

  public static LiffFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("LIFF file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static LiffFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static LiffFile FromBytes(byte[] data) => FromSpan(data);

  public static LiffFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || !data.StartsWith(Magic))
      throw new InvalidDataException("This is no Openlab LIFF file: it does not open with 00 00 FF FF impr.");

    var version = BinaryPrimitives.ReadInt32BigEndian(data[8..]);
    if (version is not (2 or 5))
      throw new InvalidDataException($"Openlab LIFF versions 2 and 5 are known, not {version}.");

    var idSeed = BinaryPrimitives.ReadUInt16BigEndian(data[14..]);
    var first = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
    var headerSize = version == 2 ? 16 : 24;
    var planes = new List<LiffPlane>();
    double? xCalibration = null, yCalibration = null;

    long at = first, previous = HeaderSize - 1;
    while (at + 8 < data.Length) {
      var fp = at;

      // Bio-Formats steps back while the tag is outside 67 to 76; never back past the tag before here.
      _Tag tag;
      while (true) {
        tag = _ReadTag(data, fp, version);
        if (tag.Number is >= ImageTag1 and <= LastTag)
          break;
        if (--fp <= previous)
          throw new InvalidDataException($"No tag found at {at}.");
      }

      var body = fp + headerSize;
      if (tag.Number is ImageTag1 or ImageTag2)
        planes.Add(_Plane(data, version, tag, body));
      else if (tag.Number == CalibrationTag && body + 26 <= data.Length) {
        var units = BinaryPrimitives.ReadInt16BigEndian(data[(int)(body + 4)..]);
        var scaling = units == 3 ? 0.001 : 1.0;
        xCalibration = BinaryPrimitives.ReadSingleBigEndian(data[(int)(body + 18)..]) * scaling;
        yCalibration = BinaryPrimitives.ReadSingleBigEndian(data[(int)(body + 22)..]) * scaling;
      }

      if (tag.Next <= fp)
        break;

      previous = fp;
      at = tag.Next;
    }

    if (planes.Count == 0)
      throw new InvalidDataException("The LIFF file holds no image tag.");

    return new() { Version = version, IdSeed = idSeed, Planes = planes, XCalibration = xCalibration, YCalibration = yCalibration };
  }

  private readonly record struct _Tag(ushort Number, ushort SubTag, long Next, string Format);

  private static _Tag _ReadTag(ReadOnlySpan<byte> data, long at, int version) {
    var size = version == 2 ? 16 : 24;
    if (at < 0 || at + size > data.Length)
      throw new InvalidDataException($"The tag at {at} is cut off.");

    var tag = data.Slice((int)at, size);
    var next = version == 2 ? BinaryPrimitives.ReadUInt32BigEndian(tag[4..]) : BinaryPrimitives.ReadInt64BigEndian(tag[4..]);
    var formatAt = version == 2 ? 8 : 12;
    return new(BinaryPrimitives.ReadUInt16BigEndian(tag), BinaryPrimitives.ReadUInt16BigEndian(tag[2..]), next, Encoding.Latin1.GetString(tag.Slice(formatAt, 4)));
  }

  private static LiffPlane _Plane(ReadOnlySpan<byte> data, int version, _Tag tag, long body) {
    var planeAt = body + ImageBodySize;
    if (planeAt > data.Length)
      throw new InvalidDataException($"The image tag at {body} is cut off.");

    var type = (LiffVolumeType)BinaryPrimitives.ReadUInt16BigEndian(data[(int)(body + 24)..]);
    if (!Enum.IsDefined(type))
      throw new InvalidDataException($"The plane type {(int)type} is not one Openlab defines.");

    var nameField = data.Slice((int)(body + 42), NameFieldSize);
    var end = nameField.IndexOf((byte)0);
    var name = Encoding.Latin1.GetString(end < 0 ? nameField : nameField[..end]).Trim();
    var planeEnd = (int)Math.Clamp(tag.Next > planeAt ? tag.Next : data.Length, planeAt, data.Length);
    var plane = data[(int)planeAt..planeEnd];
    var isPict = tag.Format.Equals("PICT", StringComparison.OrdinalIgnoreCase);

    RawImage image;
    if (version == 2) {
      if (!isPict)
        throw new InvalidDataException("A version 2 plane that is not a QuickDraw picture is not read.");

      var picture = new byte[512 + plane.Length];
      plane.CopyTo(picture.AsSpan(512));
      image = PictFile.ToRawImage(PictReader.FromBytes(picture));
    } else {
      if (plane.Length < 16)
        throw new InvalidDataException("The plane is cut off before its samples.");

      var width = BinaryPrimitives.ReadInt32BigEndian(plane);
      var height = BinaryPrimitives.ReadInt32BigEndian(plane[4..]);
      if (width < 1 || height < 1 || (long)width * height > int.MaxValue / 8)
        throw new InvalidDataException($"A plane of {width} x {height} pixels is not read.");

      var packed = Lzo1x.DecompressBounded(plane[16..], (width + 4) * 4 * height, allowTrailing: true);
      image = _Unpack(packed, width, height, type, plane);
    }

    return new() { Name = name, Type = type, IsPict = isPict, Image = image };
  }

  /// <summary>Turns unpacked LZO1X rows into a picture, as Bio-Formats lays them out.</summary>
  private static RawImage _Unpack(byte[] packed, int width, int height, LiffVolumeType type, ReadOnlySpan<byte> plane) {
    var count = width * height;
    var samples = type switch {
      LiffVolumeType.Mac16Colors or LiffVolumeType.Mac16BitColor or LiffVolumeType.Mac24BitColor => 3,
      LiffVolumeType.Mac16Greys or >= LiffVolumeType.DeepGrey9 => 2,
      _ => 1,
    };

    var rowBytes = width * samples;
    var pixels = new byte[count * samples];
    if (samples == 3 && packed.Length >= count * 4) {
      // Four bytes a pixel, the colour in the last three, rows of width + 4 pixels.
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var from = (y * (width + 4) + x) * 4 + 1;
          if (from + 3 > packed.Length)
            throw new InvalidDataException("The plane's samples are cut off.");

          packed.AsSpan(from, 3).CopyTo(pixels.AsSpan((y * width + x) * 3));
        }
    } else {
      var stride = packed.Length / height;
      if (stride - rowBytes != 16)
        stride = rowBytes;
      if ((long)stride * (height - 1) + rowBytes > packed.Length)
        throw new InvalidDataException("The plane's samples are cut off.");

      for (var y = 0; y < height; ++y)
        packed.AsSpan(y * stride, rowBytes).CopyTo(pixels.AsSpan(y * rowBytes));
    }

    switch (type) {
      case LiffVolumeType.Mac256Greys:
        _Invert(pixels);
        return new() { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = pixels };
      case LiffVolumeType.Mac256Colors: {
        // Indices stored inverted, into a table stored last entry first; turned round both, as Bio-Formats does.
        var table = plane.Length >= 257 * 8 ? plane[^(257 * 8)..] : throw new InvalidDataException("The colour table is missing.");
        _Invert(pixels);
        var palette = new byte[256 * 3];
        for (var i = 0; i < 256; ++i)
          for (var c = 0; c < 3; ++c)
            palette[(255 - i) * 3 + c] = table[i * 8 + 2 + c * 2];

        return new() { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 256 };
      }
      default:
        return new() {
          Width = width, Height = height, PixelData = pixels,
          Format = samples switch { 3 => PixelFormat.Rgb24, 2 => PixelFormat.Gray16, _ => PixelFormat.Gray8 },
        };
    }
  }

  internal static void _Invert(Span<byte> pixels) {
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)~pixels[i];
  }

  /// <summary>Whether the bytes open as a LIFF file of a known version.</summary>
  internal static bool Claims(ReadOnlySpan<byte> data)
    => data.Length >= 12 && data.StartsWith(Magic) && BinaryPrimitives.ReadInt32BigEndian(data[8..]) is 2 or 5;
}

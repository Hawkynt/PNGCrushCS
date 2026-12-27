using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Codecs.Cscd;
using FileFormat.Core;
using FileFormat.Pict;

namespace FileFormat.Liff;

/// <summary>Writes Openlab LIFF files as Bio-Formats reads them; see SPEC.md.</summary>
public static class LiffWriter {

  public static byte[] ToBytes(LiffFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Version is not (2 or 5))
      throw new ArgumentException("Openlab LIFF files are written as version 2 or 5.", nameof(file));
    if (file.Planes.Count is 0 or > ushort.MaxValue)
      throw new ArgumentException("A LIFF file has 1 to 65535 planes.", nameof(file));

    using var output = new MemoryStream();
    Span<byte> header = stackalloc byte[LiffReader.HeaderSize];
    LiffReader.Magic.CopyTo(header);
    BinaryPrimitives.WriteInt32BigEndian(header[8..], file.Version);
    BinaryPrimitives.WriteUInt16BigEndian(header[12..], (ushort)file.Planes.Count);
    BinaryPrimitives.WriteUInt16BigEndian(header[14..], file.IdSeed);
    BinaryPrimitives.WriteUInt32BigEndian(header[16..], LiffReader.HeaderSize);
    output.Write(header);

    foreach (var plane in file.Planes) {
      var (type, data) = file.Version == 2 ? _Pict(plane) : _Packed(plane);
      var tagSize = file.Version == 2 ? 16 : 24;
      var start = output.Position;
      var next = start + tagSize + LiffReader.ImageBodySize + data.Length;
      var tag = new byte[tagSize + LiffReader.ImageBodySize];
      BinaryPrimitives.WriteUInt16BigEndian(tag, LiffReader.ImageTag1);
      if (file.Version == 2) {
        BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(4), checked((uint)next));
        "PICT"u8.CopyTo(tag.AsSpan(8));
      } else {
        BinaryPrimitives.WriteInt64BigEndian(tag.AsSpan(4), next);
        "LZO "u8.CopyTo(tag.AsSpan(12));
      }

      var body = tag.AsSpan(tagSize);
      BinaryPrimitives.WriteUInt16BigEndian(body[24..], (ushort)type);
      var name = Encoding.Latin1.GetBytes(plane.Name);
      name.AsSpan(0, Math.Min(name.Length, LiffReader.NameFieldSize - 1)).CopyTo(body[42..]);
      output.Write(tag);
      output.Write(data);
    }

    return output.ToArray();
  }

  /// <summary>Width, height, 8 bytes, then the samples packed with LZO1X in rows without padding.</summary>
  private static (LiffVolumeType, byte[]) _Packed(LiffPlane plane) {
    var image = plane.Image;
    var (type, samples) = plane.Type switch {
      LiffVolumeType.Mac256Greys => (LiffVolumeType.Mac256Greys, image.EnsureFormat(PixelFormat.Gray8).PixelData.ToArray()),
      LiffVolumeType.Mac16Greys or >= LiffVolumeType.DeepGrey9 => (plane.Type, image.EnsureFormat(PixelFormat.Gray16).PixelData),
      LiffVolumeType.Mac1Bit or LiffVolumeType.Mac4Greys => (plane.Type, image.EnsureFormat(PixelFormat.Gray8).PixelData),
      LiffVolumeType.Mac16Colors or LiffVolumeType.Mac16BitColor or LiffVolumeType.Mac24BitColor => (plane.Type, image.EnsureFormat(PixelFormat.Rgb24).PixelData),
      LiffVolumeType.Mac256Colors => (plane.Type, image.EnsureFormat(PixelFormat.Indexed8).PixelData.ToArray()),
      _ => throw new ArgumentException($"Planes of type {plane.Type} are not written.", nameof(plane)),
    };

    if (type is LiffVolumeType.Mac256Greys or LiffVolumeType.Mac256Colors)
      LiffReader._Invert(samples);

    var packed = Lzo1x.Compress(samples);
    var table = type == LiffVolumeType.Mac256Colors ? _TableSize : 0;
    var data = new byte[16 + packed.Length + table];
    BinaryPrimitives.WriteInt32BigEndian(data, image.Width);
    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), image.Height);
    packed.CopyTo(data.AsSpan(16));
    if (table > 0)
      _Table(image, data.AsSpan(data.Length - table));

    return (type, data);
  }

  private const int _TableSize = 257 * 8;

  /// <summary>The colour table that ends a 256-colour plane, last colour first: each entry 2 bytes, then red, green and blue as 16 bits.</summary>
  private static void _Table(RawImage image, Span<byte> entries) {
    var palette = image.Palette ?? [];
    for (var i = 0; i < Math.Min(256, Math.Min(image.PaletteCount, palette.Length / 3)); ++i)
      for (var c = 0; c < 3; ++c)
        BinaryPrimitives.WriteUInt16BigEndian(entries[((255 - i) * 8 + 2 + c * 2)..], (ushort)(palette[i * 3 + c] * 257));
  }

  /// <summary>A QuickDraw picture without its 512-byte preamble: 24-bit colour or 256 colours.</summary>
  private static (LiffVolumeType, byte[]) _Pict(LiffPlane plane) {
    var picture = PictFile.FromRawImage(plane.Image);
    var bytes = PictWriter.ToBytes(picture);
    if (picture.BitsPerPixel == 24)
      return (LiffVolumeType.Mac24BitColor, bytes[512..]);

    // Bio-Formats reads the colour table at the end of every 256-colour plane, a QuickDraw one too; it is written there as well.
    var data = new byte[bytes.Length - 512 + _TableSize];
    bytes.AsSpan(512).CopyTo(data);
    _Table(PictFile.ToRawImage(picture), data.AsSpan(data.Length - _TableSize));
    return (LiffVolumeType.Mac256Colors, data);
  }
}

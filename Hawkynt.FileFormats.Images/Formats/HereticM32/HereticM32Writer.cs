using System;
using System.Buffers.Binary;
using System.Text;

namespace FileFormat.HereticM32;

/// <summary>Assembles an M32 texture: the 968-byte header, then every level back to back.</summary>
public static class HereticM32Writer {

  public static byte[] ToBytes(HereticM32File file) {
    var mipMaps = file.MipMaps ?? [];
    if (file.Width <= 0 || file.Height <= 0)
      throw new ArgumentException($"An M32 texture of {file.Width}x{file.Height} is no size.", nameof(file));

    if (mipMaps.Count >= HereticM32File.Levels)
      throw new ArgumentException($"An M32 texture holds at most {HereticM32File.Levels} levels; this one has {mipMaps.Count + 1}.", nameof(file));

    var total = (long)HereticM32File.HeaderSize + (long)file.Width * file.Height * 4;
    foreach (var level in mipMaps)
      total += (long)level.Width * level.Height * 4;

    var result = new byte[checked((int)total)];
    var span = result.AsSpan();
    BinaryPrimitives.WriteInt32LittleEndian(span, HereticM32File.Version);
    _Name(span, 4, file.Name);
    _Name(span, 4 + HereticM32File.NameLength, file.AltName);
    _Name(span, 4 + 2 * HereticM32File.NameLength, file.AnimName);
    _Name(span, 4 + 3 * HereticM32File.NameLength, file.DamageName);

    var at = HereticM32File.HeaderSize;
    _Level(span, 0, ref at, file.Width, file.Height, file.PixelData);
    for (var i = 0; i < mipMaps.Count; ++i)
      _Level(span, i + 1, ref at, mipMaps[i].Width, mipMaps[i].Height, mipMaps[i].PixelData);

    var surface = span[HereticM32File.SurfaceOffset..];
    BinaryPrimitives.WriteInt32LittleEndian(surface, file.Flags);
    BinaryPrimitives.WriteInt32LittleEndian(surface[4..], file.Contents);
    BinaryPrimitives.WriteInt32LittleEndian(surface[8..], file.Value);
    BinaryPrimitives.WriteSingleLittleEndian(surface[12..], file.ScaleX);
    BinaryPrimitives.WriteSingleLittleEndian(surface[16..], file.ScaleY);
    BinaryPrimitives.WriteInt32LittleEndian(surface[20..], file.MipScale);

    _Name(span, HereticM32File.DetailOffset, file.DetailName);
    var detail = span[(HereticM32File.DetailOffset + HereticM32File.NameLength)..];
    BinaryPrimitives.WriteSingleLittleEndian(detail, file.DetailScaleX);
    BinaryPrimitives.WriteSingleLittleEndian(detail[4..], file.DetailScaleY);
    BinaryPrimitives.WriteSingleLittleEndian(detail[8..], file.DetailU);
    BinaryPrimitives.WriteSingleLittleEndian(detail[12..], file.DetailV);
    BinaryPrimitives.WriteSingleLittleEndian(detail[16..], file.DetailAlpha);
    BinaryPrimitives.WriteInt32LittleEndian(detail[20..], file.DetailSourceBlendMode);
    BinaryPrimitives.WriteInt32LittleEndian(detail[24..], file.DetailDestinationBlendMode);

    var tail = file.Tail ?? [];
    tail.AsSpan(0, Math.Min(tail.Length, HereticM32File.TailLength)).CopyTo(span[HereticM32File.TailOffset..]);
    return result;
  }

  private static void _Level(Span<byte> span, int index, ref int at, int width, int height, byte[]? pixels) {
    // A level of no width would end the chain early on reading and hide the ones after it.
    if (width <= 0 || height <= 0)
      throw new ArgumentException($"M32 level {index} of {width}x{height} is no size.");

    BinaryPrimitives.WriteInt32LittleEndian(span[(HereticM32File.WidthsOffset + index * 4)..], width);
    BinaryPrimitives.WriteInt32LittleEndian(span[(HereticM32File.HeightsOffset + index * 4)..], height);
    BinaryPrimitives.WriteInt32LittleEndian(span[(HereticM32File.OffsetsOffset + index * 4)..], at);
    var size = width * height * 4;
    (pixels ?? []).AsSpan(0, Math.Min(pixels?.Length ?? 0, size)).CopyTo(span[at..]);
    at += size;
  }

  /// <summary>Writes a name into its fixed field, truncated to leave its terminating NUL.</summary>
  private static void _Name(Span<byte> span, int offset, string? name) {
    var bytes = Encoding.Latin1.GetBytes(name ?? "");
    bytes.AsSpan(0, Math.Min(bytes.Length, HereticM32File.NameLength - 1)).CopyTo(span[offset..]);
  }
}

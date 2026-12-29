using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.PhotoshopBrush;

/// <summary>Assembles the bytes of sets of Photoshop brushes.</summary>
public static class PhotoshopBrushWriter {

  /// <summary>Photoshop gives a tip 56 channels, of which only the last is there, and two masks, which are not.</summary>
  private const int _CHANNELS = 56;

  /// <summary>The fixed length readers expect of an id, a GUID in letters.</summary>
  private const int _ID_LENGTH = 36;

  public static byte[] ToBytes(PhotoshopBrushFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.SampledBrushes.Any())
      throw new ArgumentException("A Photoshop brush file has at least one sampled brush.", nameof(file));

    if (file.Brushes.Count > ushort.MaxValue)
      throw new ArgumentException($"{file.Brushes.Count} brushes; a Photoshop brush file is written with up to {ushort.MaxValue}.", nameof(file));

    using var result = new MemoryStream();
    _WriteShort(result, file.Version);
    switch (file.Version) {
      case 1 or 2:
        _WriteShort(result, file.Brushes.Count);
        foreach (var brush in file.Brushes)
          _WriteBrush(result, brush, file.Version);

        return result.ToArray();
      case 6 or 7 or 9 or 10 when file.SubVersion is 1 or 2:
        _WriteShort(result, file.SubVersion);
        _WriteSection(result, "samp", _Tips(file));
        foreach (var section in file.Sections)
          _WriteSection(result, section.Key, section.Data);

        return result.ToArray();
      default:
        throw new ArgumentException($"There are no Photoshop brushes of version {file.Version}.{file.SubVersion}.", nameof(file));
    }
  }

  private static void _WriteBrush(Stream result, PhotoshopBrushEntry brush, int version) {
    using var content = new MemoryStream();
    _WriteInt(content, (int)brush.Miscellaneous);
    _WriteShort(content, brush.Spacing);
    switch (brush) {
      case PhotoshopComputedBrush computed:
        _WriteShort(content, computed.Diameter);
        _WriteShort(content, computed.Roundness);
        _WriteShort(content, computed.Angle);
        _WriteShort(content, computed.Hardness);
        break;
      case PhotoshopSampledBrush sampled:
        if (version == 2)
          _WriteName(content, sampled.Name);

        content.WriteByte(sampled.IsAntialiased ? (byte)1 : (byte)0);
        _WriteShortBounds(content, sampled);
        _WriteTip(content, sampled);
        break;
    }

    _WriteShort(result, brush is PhotoshopComputedBrush ? PhotoshopBrushReader.Computed : PhotoshopBrushReader.Sampled);
    _WriteInt(result, (int)content.Length);
    content.WriteTo(result);
  }

  private static void _WriteName(Stream result, string? name) {
    if (name == null) {
      _WriteInt(result, 0);
      return;
    }

    var text = Encoding.BigEndianUnicode.GetBytes(name.Replace("\0", string.Empty) + '\0');
    _WriteInt(result, text.Length / 2);
    result.Write(text);
  }

  private static byte[] _Tips(PhotoshopBrushFile file) {
    using var result = new MemoryStream();
    foreach (var brush in file.Brushes) {
      if (brush is not PhotoshopSampledBrush tip)
        throw new ArgumentException($"Version {file.Version} has computed brushes in its descriptors only.", nameof(file));

      var id = Encoding.Latin1.GetBytes(tip.Id ?? string.Empty);
      if (id.Length != _ID_LENGTH)
        throw new ArgumentException($"The id of a Photoshop brush tip has {_ID_LENGTH} characters, not {id.Length}.", nameof(file));

      using var entry = new MemoryStream();
      entry.WriteByte((byte)id.Length);
      entry.Write(id);
      if (file.SubVersion == 1) {
        _WriteShortBounds(entry, tip);
        _WriteShort(entry, tip.BitDepth);
        _WriteTip(entry, tip);
      } else
        _WriteArrayList(entry, tip);

      _WritePadded(result, entry.ToArray());
    }

    return result.ToArray();
  }

  /// <summary>Photoshop's virtual memory array list as it holds a tip; every length counts what follows it.</summary>
  private static void _WriteArrayList(Stream result, PhotoshopSampledBrush tip) {
    using var channel = new MemoryStream();
    _WriteInt(channel, tip.BitDepth);
    _WriteTip(channel, tip);

    // A channel that is not there is a zero, one that is a 1 and its length.
    var absent = (_CHANNELS - 1) * 4;
    _WriteShort(result, 1);
    _WriteShort(result, 0);
    _WriteInt(result, 3);
    _WriteInt(result, 4 * 4 + 4 + absent + 4 + 4 + (int)channel.Length + 2 * 4);
    _WriteBounds(result, tip);
    _WriteInt(result, _CHANNELS);
    result.Write(new byte[absent]);
    _WriteInt(result, 1);
    _WriteInt(result, (int)channel.Length);
    channel.WriteTo(result);
    result.Write(new byte[2 * 4]);
  }

  private static void _WriteSection(Stream result, string key, byte[] data) {
    var name = Encoding.Latin1.GetBytes(key);
    if (name.Length != 4)
      throw new ArgumentException($"A section has 4 characters for a key, not \"{key}\".", nameof(key));

    result.Write("8BIM"u8);
    result.Write(name);
    _WritePadded(result, data);
  }

  private static void _WritePadded(Stream result, byte[] data) {
    _WriteInt(result, data.Length);
    result.Write(data);
    result.Write(new byte[-data.Length & 3]);
  }

  private static void _WriteTip(Stream result, PhotoshopSampledBrush tip) {
    if (tip.Width is < 1 or > PhotoshopSampledBrush.MaximumSize || tip.Height is < 1 or > PhotoshopSampledBrush.MaximumSize)
      throw new ArgumentException($"A Photoshop brush of {tip.Width}x{tip.Height} pixels; each side has 1 to {PhotoshopSampledBrush.MaximumSize}.", nameof(tip));

    if (tip.BitDepth is not (1 or 8 or 16))
      throw new ArgumentException($"A Photoshop brush has 1, 8 or 16 bits a pixel, not {tip.BitDepth}.", nameof(tip));

    var size = tip.Stride * tip.Height;
    if (tip.PixelData.Length != size)
      throw new ArgumentException($"A Photoshop brush of {tip.Width}x{tip.Height} pixels takes {size} bytes, not {tip.PixelData.Length}.", nameof(tip));

    // GIMP does not read packed tips of 16 bits, so those stay as they are.
    var packed = tip.BitDepth == 16 ? null : _Pack(tip);
    var isPacked = packed != null && packed.Length < size;
    _WriteBounds(result, tip);
    _WriteShort(result, tip.BitDepth);
    result.WriteByte(isPacked ? (byte)1 : (byte)0);
    result.Write(isPacked ? packed : tip.PixelData);
  }

  private static byte[] _Pack(PhotoshopSampledBrush tip) {
    using var lengths = new MemoryStream();
    using var rows = new MemoryStream();
    for (var y = 0; y < tip.Height; ++y) {
      var start = rows.Length;
      _PackRow(rows, tip.PixelData.AsSpan(y * tip.Stride, tip.Stride));
      _WriteShort(lengths, (int)(rows.Length - start));
    }

    rows.WriteTo(lengths);
    return lengths.ToArray();
  }

  /// <summary>
  /// Packs as Photoshop does: two of a kind make a run, but only three end a row of others. Tips it cut into tiles
  /// have more runs than that.
  /// </summary>
  private static void _PackRow(Stream result, ReadOnlySpan<byte> row) {
    while (!row.IsEmpty) {
      var run = _Run(row);
      if (run > 1) {
        result.WriteByte((byte)(257 - run));
        result.WriteByte(row[0]);
        row = row[run..];
        continue;
      }

      var count = 1;
      while (count < row.Length && count < PackBits.MaxRun && _Run(row[count..]) < 3)
        ++count;

      result.WriteByte((byte)(count - 1));
      result.Write(row[..count]);
      row = row[count..];
    }
  }

  /// <summary>How often the first byte is repeated, as far as one command goes.</summary>
  private static int _Run(ReadOnlySpan<byte> data) {
    var limit = Math.Min(data.Length, PackBits.MaxRun);
    var end = data[1..limit].IndexOfAnyExcept(data[0]);
    return end < 0 ? limit : end + 1;
  }

  private static void _WriteBounds(Stream result, PhotoshopSampledBrush tip) {
    _WriteInt(result, tip.Top);
    _WriteInt(result, tip.Left);
    _WriteInt(result, checked(tip.Top + tip.Height));
    _WriteInt(result, checked(tip.Left + tip.Width));
  }

  /// <summary>The bounds once more in 16 bits, cut off where they do not fit; readers go by the long ones.</summary>
  private static void _WriteShortBounds(Stream result, PhotoshopSampledBrush tip) {
    foreach (var edge in (ReadOnlySpan<long>)[tip.Top, tip.Left, (long)tip.Top + tip.Height, (long)tip.Left + tip.Width])
      _WriteShort(result, (int)Math.Clamp(edge, short.MinValue, short.MaxValue));
  }

  private static void _WriteShort(Stream result, int value) {
    Span<byte> bytes = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)value);
    result.Write(bytes);
  }

  private static void _WriteInt(Stream result, int value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteInt32BigEndian(bytes, value);
    result.Write(bytes);
  }
}

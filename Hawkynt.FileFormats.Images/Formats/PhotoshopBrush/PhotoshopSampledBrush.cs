using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FileFormat.Core;

namespace FileFormat.PhotoshopBrush;

/// <summary>A brush whose tip is a picture: how much paint each pixel takes, from none at 0 to all.</summary>
public sealed record PhotoshopSampledBrush : PhotoshopBrushEntry {

  /// <summary>The largest width and height that is read and written. GIMP and ag-psd have the same limit, Photoshop makes 5000.</summary>
  public const int MaximumSize = 10000;

  /// <summary>What stands for full paint in 16 bits; files that go beyond it use all 16 bits.</summary>
  private const int _PHOTOSHOP_FULL = 32768;

  /// <summary>The brush's name, or null where the file has no place for one: version 2 has, version 6 and up only in their descriptors.</summary>
  public string? Name { get; init; }

  /// <summary>By which the descriptors of version 6 and up find the tip, a GUID of 36 characters; null before.</summary>
  public string? Id { get; init; }

  /// <summary>Whether the edge is smoothed while painting; versions 1 and 2 only.</summary>
  public bool IsAntialiased { get; init; }

  /// <summary>Where the tip lay in the picture it was taken from.</summary>
  public int Left { get; init; }

  /// <summary>Where the tip lay in the picture it was taken from.</summary>
  public int Top { get; init; }

  /// <summary>Width in pixels.</summary>
  public required int Width { get; init; }

  /// <summary>Height in pixels.</summary>
  public required int Height { get; init; }

  /// <summary>Bits a pixel: 1, 8 or 16.</summary>
  public int BitDepth { get; init; } = 8;

  /// <summary>The samples as stored but unpacked, row by row from the top, each row in whole bytes and 16 bits big-endian.</summary>
  public required byte[] PixelData { get; init; }

  /// <summary>How many bytes a row takes.</summary>
  public int Stride => StrideOf(this.Width, this.BitDepth);

  internal static int StrideOf(int width, int bitDepth) => (width * bitDepth + 7) / 8;

  /// <summary>The tip as it paints: black on white paper.</summary>
  internal RawImage Draw() {
    List<TextMetadataEntry> texts = [new(PhotoshopBrushFile.SpacingKey, this.Spacing.ToString(CultureInfo.InvariantCulture))];
    if (!string.IsNullOrEmpty(this.Name))
      texts.Add(new(PhotoshopBrushFile.NameKey, this.Name));
    if (!string.IsNullOrEmpty(this.Id))
      texts.Add(new(PhotoshopBrushFile.IdKey, this.Id));

    return new() {
      Width = this.Width,
      Height = this.Height,
      Format = this.BitDepth == 16 ? PixelFormat.Gray16 : PixelFormat.Gray8,
      PixelData = this.BitDepth switch {
        1 => this._DrawBits(),
        8 => Invert(this.PixelData),
        16 => _DrawWords(this.PixelData),
        _ => throw new InvalidDataException($"A Photoshop brush has 1, 8 or 16 bits a pixel, not {this.BitDepth}."),
      },
      Metadata = new() { TextEntries = texts },
    };
  }

  /// <summary>Turns paint into darkness and back.</summary>
  internal static byte[] Invert(ReadOnlySpan<byte> samples) {
    var result = new byte[samples.Length];
    for (var i = 0; i < result.Length; ++i)
      result[i] = (byte)~samples[i];

    return result;
  }

  private byte[] _DrawBits() {
    var result = new byte[this.Width * this.Height];
    for (var y = 0; y < this.Height; ++y)
      for (var x = 0; x < this.Width; ++x)
        if ((this.PixelData[y * this.Stride + x / 8] & 0x80 >> x % 8) == 0)
          result[y * this.Width + x] = byte.MaxValue;

    return result;
  }

  /// <summary>Photoshop counts from 0 to 32768 in 16 bits. A tip with a larger value counts to 65535, as ag-psd found.</summary>
  private static byte[] _DrawWords(ReadOnlySpan<byte> samples) {
    var full = _PHOTOSHOP_FULL;
    for (var i = 0; i < samples.Length; i += 2)
      if (BinaryPrimitives.ReadUInt16BigEndian(samples[i..]) > _PHOTOSHOP_FULL) {
        full = ushort.MaxValue;
        break;
      }

    var result = new byte[samples.Length];
    for (var i = 0; i < samples.Length; i += 2) {
      var paint = (BinaryPrimitives.ReadUInt16BigEndian(samples[i..]) * (long)ushort.MaxValue + full / 2) / full;
      BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(i), (ushort)(ushort.MaxValue - paint));
    }

    return result;
  }
}

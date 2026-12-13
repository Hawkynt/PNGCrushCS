using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.LotusManuscript;

/// <summary>Lotus Manuscript BIT/RLE monochrome pictures, including their two resolution fields.</summary>
/// <remarks>Based on the layout decoded by Deark's lotus_mscr module.</remarks>
public readonly record struct LotusManuscriptFile
  : IImageFormatReader<LotusManuscriptFile>, IImageToRawImage<LotusManuscriptFile>,
    IImageFromRawImage<LotusManuscriptFile>, IImageFormatWriter<LotusManuscriptFile>, IImageInfoReader<LotusManuscriptFile> {

  private const int _HEADER_SIZE = 9;
  private const int _MAX_WIDTH = ushort.MaxValue * 8;
  private const int _MAX_PIXELS = 100_000_000;
  private static readonly byte[] _Palette = [255, 255, 255, 0, 0, 0];

  static string IImageFormatMetadata<LotusManuscriptFile>.PrimaryExtension => ".bit";
  static string[] IImageFormatMetadata<LotusManuscriptFile>.FileExtensions => [".bit", ".rle"];
  static VideoMode[] IImageFormatMetadata<LotusManuscriptFile>.VideoModes => [
    new("Bilevel", [(new IntegerRange(8, _MAX_WIDTH, step: 8), new IntegerRange(1, ushort.MaxValue))], [2]),
  ];
  static bool? IImageFormatMetadata<LotusManuscriptFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => _TryHeader(header, out _, out _, out _, out _);

  public int Width { get; init; }
  public int Height { get; init; }
  /// <summary>First and second density values, preserved in their original field order.</summary>
  public ushort Density1 { get; init; }
  public ushort Density2 { get; init; }
  public bool Compressed { get; init; }
  /// <summary>One pixel index per pixel, zero white, one black.</summary>
  public byte[] PixelData { get; init; }

  private static bool _ValidSize(int width, int height) => width is >= 8 and <= _MAX_WIDTH
    && (width & 7) == 0 && height is > 0 and <= ushort.MaxValue && (long)width * height <= _MAX_PIXELS;

  private static bool _TryHeader(ReadOnlySpan<byte> data, out int width, out int height, out bool compressed, out int count) {
    width = height = count = 0;
    compressed = false;
    if (data.Length < _HEADER_SIZE || data[0] is not ((byte)'B' or (byte)'R'))
      return false;
    compressed = data[0] == 'R';
    height = BinaryPrimitives.ReadUInt16LittleEndian(data[5..]);
    width = BinaryPrimitives.ReadUInt16LittleEndian(data[7..]) * 8;
    if (!_ValidSize(width, height))
      return false;
    count = width * height;
    if (!compressed)
      return data.Length == _HEADER_SIZE + count / 8;

    // Validate all run lengths before allocating, including the zero-means-128 code.
    var remaining = count;
    foreach (var run in data[_HEADER_SIZE..]) {
      var length = run & 127;
      remaining -= length == 0 ? 128 : length;
      if (remaining < 0)
        return false;
    }
    return remaining == 0;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _TryHeader(header, out var width, out var height, out var compressed, out _)
      ? new ImageInfo(width, height, 1, "Monochrome", compressed ? "RLE" : "None") : null;

  public static LotusManuscriptFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_TryHeader(data, out var width, out var height, out var compressed, out var count))
      throw new InvalidDataException("Invalid Lotus Manuscript header, geometry or bitmap length.");
    byte[] pixels;
    if (compressed) {
      pixels = new byte[count];
      var position = 0;
      foreach (var run in data[_HEADER_SIZE..]) {
        var length = run & 127;
        if (length == 0)
          length = 128;
        pixels.AsSpan(position, length).Fill((byte)(run >> 7));
        position += length;
      }
    } else
      pixels = BilevelRows.Unpack(data[_HEADER_SIZE..], width, height);

    return new() {
      Width = width, Height = height, Compressed = compressed, PixelData = pixels,
      Density1 = BinaryPrimitives.ReadUInt16LittleEndian(data[1..]),
      Density2 = BinaryPrimitives.ReadUInt16LittleEndian(data[3..]),
    };
  }

  public static RawImage ToRawImage(LotusManuscriptFile file) => new() {
    Width = file.Width, Height = file.Height, Format = PixelFormat.Indexed8,
    PixelData = file.PixelData[..], Palette = _Palette[..], PaletteCount = 2,
    // The ordering of unequal density fields is not established by Deark; do not guess.
    Metadata = file.Density1 == file.Density2 && file.Density1 != 0
      ? new ImageMetadata { DpiX = file.Density1, DpiY = file.Density2 } : null,
  };

  public static LotusManuscriptFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > _MAX_WIDTH || image.Height < 1)
      throw new ArgumentException("Lotus Manuscript dimensions exceed the supported bounds.", nameof(image));
    var width = (image.Width + 7) & ~7;
    if (!_ValidSize(width, image.Height))
      throw new ArgumentException("Lotus Manuscript dimensions exceed the supported bounds.", nameof(image));
    if (width != image.Width)
      image = image.SampleTo(width, image.Height);
    var density = image.Metadata?.DpiX is { } x && x == image.Metadata.DpiY && double.IsFinite(x) && x is >= 1 and <= ushort.MaxValue
      ? (ushort)Math.Round(x) : (ushort)300;
    return new() { Width = width, Height = image.Height, Density1 = density, Density2 = density,
      PixelData = BilevelRows.Threshold(image, setWhenDark: true), Compressed = false };
  }

  public static byte[] ToBytes(LotusManuscriptFile file) {
    if (!_ValidSize(file.Width, file.Height) || file.PixelData is null || file.PixelData.Length != file.Width * file.Height)
      throw new ArgumentException("Invalid Lotus Manuscript dimensions or raster length.", nameof(file));
    foreach (var index in file.PixelData)
      if (index > 1)
        throw new ArgumentException("Lotus Manuscript pixels must be zero or one.", nameof(file));

    byte[] raster;
    if (file.Compressed) {
      var output = new List<byte>();
      for (var position = 0; position < file.PixelData.Length;) {
        var index = file.PixelData[position];
        var length = 1;
        while (length < 128 && position + length < file.PixelData.Length && file.PixelData[position + length] == index)
          ++length;
        output.Add((byte)((index << 7) | (length & 127)));
        position += length;
      }
      raster = output.ToArray();
    } else
      raster = BilevelRows.Pack(file.PixelData, file.Width, file.Height);
    var result = new byte[_HEADER_SIZE + raster.Length];
    result[0] = (byte)(file.Compressed ? 'R' : 'B');
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1), file.Density1);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(3), file.Density2);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(5), (ushort)file.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(7), (ushort)(file.Width / 8));
    raster.CopyTo(result, _HEADER_SIZE);
    return result;
  }
}

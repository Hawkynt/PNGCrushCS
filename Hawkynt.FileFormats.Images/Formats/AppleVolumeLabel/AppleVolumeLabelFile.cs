using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.AppleVolumeLabel;

/// <summary>Apple boot volume label: a five-byte header and Macintosh grayscale palette indices.</summary>
/// <remarks>Classic 12-pixel labels as documented by rEFIt; non-gray Macintosh palette entries display as white.</remarks>
public readonly record struct AppleVolumeLabelFile
  : IImageFormatReader<AppleVolumeLabelFile>, IImageToRawImage<AppleVolumeLabelFile>,
    IImageFromRawImage<AppleVolumeLabelFile>, IImageFormatWriter<AppleVolumeLabelFile>,
    IImageInfoReader<AppleVolumeLabelFile> {

  private const int _HEADER_SIZE = 5;
  private const int _HEIGHT = 12;
  private const int _MAX_WIDTH = ushort.MaxValue;
  private static ReadOnlySpan<byte> _GrayCodes => [0x00, 0xF6, 0xF7, 0x2A, 0xF8, 0xF9, 0x55, 0xFA,
    0xFB, 0x80, 0xFC, 0xFD, 0xAB, 0xFE, 0xFF, 0xD6];

  static string IImageFormatMetadata<AppleVolumeLabelFile>.PrimaryExtension => ".disk_label";
  static string[] IImageFormatMetadata<AppleVolumeLabelFile>.FileExtensions => [".disk_label", ".vollabel"];
  static VideoMode[] IImageFormatMetadata<AppleVolumeLabelFile>.VideoModes => [
    new("Classic label", [(new IntegerRange(1, _MAX_WIDTH), new IntegerRange(_HEIGHT, _HEIGHT))], [16]),
  ];
  static bool? IImageFormatMetadata<AppleVolumeLabelFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => _TryWidth(header, out _);

  public int Width { get; init; }
  public int Height => _HEIGHT;
  /// <summary>The native Macintosh palette indices; non-gray indices are retained on rewrite.</summary>
  public byte[] PixelData { get; init; }

  private static bool _TryWidth(ReadOnlySpan<byte> data, out int width) {
    width = 0;
    if (data.Length < _HEADER_SIZE || data[0] != 1 || BinaryPrimitives.ReadUInt16BigEndian(data[3..]) != _HEIGHT)
      return false;
    width = BinaryPrimitives.ReadUInt16BigEndian(data[1..]);
    return width > 0 && data.Length == _HEADER_SIZE + width * _HEIGHT;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _TryWidth(header, out var width) ? new ImageInfo(width, _HEIGHT, 8, "Grayscale (16 shades)", "None") : null;

  public static AppleVolumeLabelFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_TryWidth(data, out var width))
      throw new InvalidDataException("Invalid Apple volume label version, dimensions or pixel count.");
    return new() { Width = width, PixelData = data[_HEADER_SIZE..].ToArray() };
  }

  public static RawImage ToRawImage(AppleVolumeLabelFile file) {
    var gray = new byte[file.PixelData.Length];
    for (var i = 0; i < gray.Length; ++i) {
      var index = _GrayCodes.IndexOf(file.PixelData[i]);
      gray[i] = (byte)(255 - Math.Max(index, 0) * 17);
    }
    return new() { Width = file.Width, Height = _HEIGHT, Format = PixelFormat.Gray8, PixelData = gray };
  }

  public static AppleVolumeLabelFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("Apple volume label requires positive dimensions.", nameof(image));
    var width = Math.Min(image.Width, _MAX_WIDTH);
    if (image.Height != _HEIGHT || image.Width != width)
      image = image.SampleTo(width, _HEIGHT);
    var gray = image.EnsureFormat(PixelFormat.Gray8);
    var pixels = new byte[width * _HEIGHT];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = _GrayCodes[(255 - gray.PixelData[i] + 8) / 17];
    return new() { Width = width, PixelData = pixels };
  }

  public static byte[] ToBytes(AppleVolumeLabelFile file) {
    if (file.Width is < 1 or > _MAX_WIDTH || file.PixelData is null || file.PixelData.Length != file.Width * _HEIGHT)
      throw new ArgumentException("Invalid Apple volume label dimensions or pixel count.", nameof(file));
    var result = new byte[_HEADER_SIZE + file.PixelData.Length];
    result[0] = 1;
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(1), (ushort)file.Width);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(3), _HEIGHT);
    file.PixelData.CopyTo(result, _HEADER_SIZE);
    return result;
  }
}

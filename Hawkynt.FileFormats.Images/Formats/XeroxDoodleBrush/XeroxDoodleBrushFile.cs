using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.XeroxDoodleBrush;

/// <summary>A Xerox Doodle brush: a 16-byte header followed by word-aligned, MSB-first monochrome rows.</summary>
/// <remarks>Bit zero is black; bit one is white. Based on Netpbm's brushtopbm and pbmtobrush.</remarks>
public readonly record struct XeroxDoodleBrushFile
  : IImageFormatReader<XeroxDoodleBrushFile>, IImageToRawImage<XeroxDoodleBrushFile>,
    IImageFromRawImage<XeroxDoodleBrushFile>, IImageFormatWriter<XeroxDoodleBrushFile>,
    IImageInfoReader<XeroxDoodleBrushFile> {

  private const int _HEADER_SIZE = 16;
  private const int _MAX_SIDE = ushort.MaxValue;
  // Limit decoded allocation independently of the packed input size.
  private const int _MAX_PIXELS = 100_000_000;
  private static readonly byte[] _Palette = [0, 0, 0, 255, 255, 255];

  static string IImageFormatMetadata<XeroxDoodleBrushFile>.PrimaryExtension => ".brush";
  static string[] IImageFormatMetadata<XeroxDoodleBrushFile>.FileExtensions => [".brush"];
  static VideoMode[] IImageFormatMetadata<XeroxDoodleBrushFile>.VideoModes => [
    new("Monochrome", [(new IntegerRange(1, _MAX_SIDE), new IntegerRange(1, _MAX_SIDE))], [2]),
  ];
  static bool? IImageFormatMetadata<XeroxDoodleBrushFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => _TryGeometry(header, out _, out _);

  public int Width { get; init; }
  public int Height { get; init; }
  /// <summary>One index per pixel, zero for black and one for white.</summary>
  public byte[] PixelData { get; init; }
  private byte[]? OriginalBytes { get; init; }

  private static int _Stride(int width) => ((width + 15) / 16) * 2;
  private static bool _ValidSize(int width, int height)
    => width is > 0 and <= _MAX_SIDE && height is > 0 and <= _MAX_SIDE && (long)width * height <= _MAX_PIXELS;

  private static bool _TryGeometry(ReadOnlySpan<byte> data, out int width, out int height) {
    width = height = 0;
    if (data.Length < _HEADER_SIZE || data[0] != 1 || data[1] != 0)
      return false;
    width = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    height = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
    return _ValidSize(width, height) && data.Length == _HEADER_SIZE + (long)_Stride(width) * height;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _TryGeometry(header, out var width, out var height) ? new ImageInfo(width, height, 1, "Monochrome", "None") : null;

  public static XeroxDoodleBrushFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_TryGeometry(data, out var width, out var height))
      throw new InvalidDataException("Invalid Xerox Doodle brush header, dimensions or word-aligned bitmap length.");

    return new() {
      Width = width, Height = height,
      PixelData = PackedRows.Unpack(data[_HEADER_SIZE..], width, height, 1, _Stride(width)),
      OriginalBytes = data.ToArray(),
    };
  }

  public static RawImage ToRawImage(XeroxDoodleBrushFile file) => new() {
    Width = file.Width, Height = file.Height, Format = PixelFormat.Indexed8,
    PixelData = file.PixelData[..], Palette = _Palette[..], PaletteCount = 2,
  };

  public static XeroxDoodleBrushFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (!_ValidSize(image.Width, image.Height))
      throw new ArgumentException("Xerox brush dimensions exceed the supported bounds.", nameof(image));
    return new() { Width = image.Width, Height = image.Height, PixelData = BilevelRows.Threshold(image, setWhenDark: false) };
  }

  public static byte[] ToBytes(XeroxDoodleBrushFile file) {
    if (!_ValidSize(file.Width, file.Height) || file.PixelData is null || file.PixelData.Length != (long)file.Width * file.Height)
      throw new ArgumentException("Invalid Xerox brush dimensions or pixel count.", nameof(file));
    foreach (var index in file.PixelData)
      if (index > 1)
        throw new ArgumentException("Xerox brush indices must be zero or one.", nameof(file));

    var stride = _Stride(file.Width);
    var result = file.OriginalBytes is { } original && _TryGeometry(original, out var ow, out var oh)
      && ow == file.Width && oh == file.Height ? original[..] : new byte[_HEADER_SIZE + stride * file.Height];
    result[0] = 1;
    result[1] = 0;
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(2), (ushort)file.Width);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(4), (ushort)file.Height);
    // Preserve unaddressed bits and reserved header bytes on file-to-file rewrites.
    for (var y = 0; y < file.Height; ++y)
      for (var x = 0; x < file.Width; ++x) {
        var offset = _HEADER_SIZE + y * stride + (x >> 3);
        var mask = 1 << (7 - (x & 7));
        result[offset] = (byte)((result[offset] & ~mask) | (file.PixelData[y * file.Width + x] == 0 ? 0 : mask));
      }
    return result;
  }
}

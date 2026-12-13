using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.YoungPicasso;

/// <summary>Young Picasso PPR pictures with the fixed DOS sixteen-colour palette.</summary>
/// <remarks>Three-byte run packets contain two four-bit colours and two eight-bit counts. The rows are bottom-up.</remarks>
public readonly record struct YoungPicassoFile
  : IImageFormatReader<YoungPicassoFile>, IImageToRawImage<YoungPicassoFile>,
    IImageFromRawImage<YoungPicassoFile>, IImageFormatWriter<YoungPicassoFile>, IImageInfoReader<YoungPicassoFile> {

  private const int _HEADER_SIZE = 24;
  private const int _BITS_PER_PIXEL_OFFSET = 21;
  private const int _MAX_SIDE = ushort.MaxValue;
  private const int _MAX_PIXELS = 100_000_000;
  private static ReadOnlySpan<byte> _Magic => [(byte)'P', 0, 0, (byte)'P', 0, 0, (byte)'R', 0, 0];
  private static readonly byte[] _Palette = VgaPalette.Default256[..48];

  static string IImageFormatMetadata<YoungPicassoFile>.PrimaryExtension => ".yp";
  static string[] IImageFormatMetadata<YoungPicassoFile>.FileExtensions => [".yp"];
  static VideoMode[] IImageFormatMetadata<YoungPicassoFile>.VideoModes => [
    new("EGA", [(new IntegerRange(1, _MAX_SIDE), new IntegerRange(1, _MAX_SIDE))], [16]),
  ];
  static bool? IImageFormatMetadata<YoungPicassoFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => _TryHeader(header, out _, out _);

  public int Width { get; init; }
  public int Height { get; init; }
  public byte[] PixelData { get; init; }
  private byte[]? OriginalHeader { get; init; }

  private static bool _ValidSize(int width, int height)
    => width is > 0 and <= _MAX_SIDE && height is > 0 and <= _MAX_SIDE && (long)width * height <= _MAX_PIXELS;

  private static bool _TryHeader(ReadOnlySpan<byte> data, out int width, out int height) {
    width = height = 0;
    if (data.Length < _HEADER_SIZE || !data[..9].SequenceEqual(_Magic) || (data.Length - _HEADER_SIZE) % 3 != 0)
      return false;
    width = (data[9] << 8) | data[12];
    height = (data[15] << 8) | data[18];
    if (!_ValidSize(width, height))
      return false;
    var remaining = width * height;
    for (var at = _HEADER_SIZE; at < data.Length; at += 3) {
      remaining -= data[at + 1] + data[at + 2];
      if (remaining < 0)
        return false;
    }
    return remaining == 0;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _TryHeader(header, out var width, out var height)
      ? new ImageInfo(width, height, 4, "Indexed EGA", "RLE") : null;

  public static YoungPicassoFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_TryHeader(data, out var width, out var height))
      throw new InvalidDataException("Invalid Young Picasso PPR header or run lengths.");
    var pixels = new byte[width * height];
    var position = 0;
    for (var at = _HEADER_SIZE; at < data.Length; at += 3) {
      _FillRun(pixels, width, height, ref position, (byte)(data[at] >> 4), data[at + 1]);
      _FillRun(pixels, width, height, ref position, (byte)(data[at] & 15), data[at + 2]);
    }
    return new() { Width = width, Height = height, PixelData = pixels, OriginalHeader = data[.._HEADER_SIZE].ToArray() };
  }

  private static void _FillRun(byte[] pixels, int width, int height, ref int position, byte color, int count) {
    while (count > 0) {
      var column = position % width;
      var row = height - 1 - position / width;
      var take = Math.Min(width - column, count);
      pixels.AsSpan(row * width + column, take).Fill(color);
      position += take;
      count -= take;
    }
  }

  public static RawImage ToRawImage(YoungPicassoFile file) => new() {
    Width = file.Width, Height = file.Height, Format = PixelFormat.Indexed8,
    PixelData = file.PixelData[..], Palette = _Palette[..], PaletteCount = 16,
  };

  public static YoungPicassoFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (!_ValidSize(image.Width, image.Height))
      throw new ArgumentException("Young Picasso dimensions exceed the supported bounds.", nameof(image));
    var indexed = image.EnsureIndexed(PixelFormat.Indexed8, _Palette);
    return new() { Width = image.Width, Height = image.Height, PixelData = indexed.PixelData[..] };
  }

  public static byte[] ToBytes(YoungPicassoFile file) {
    if (!_ValidSize(file.Width, file.Height) || file.PixelData is null || file.PixelData.Length != file.Width * file.Height)
      throw new ArgumentException("Invalid Young Picasso dimensions or pixel count.", nameof(file));
    foreach (var index in file.PixelData)
      if (index > 15)
        throw new ArgumentException("Young Picasso indices must be between zero and fifteen.", nameof(file));

    var header = file.OriginalHeader is { Length: _HEADER_SIZE } original ? original[..] : _FreshHeader();
    _Magic.CopyTo(header);
    header[9] = (byte)(file.Width >> 8);
    header[12] = (byte)file.Width;
    header[15] = (byte)(file.Height >> 8);
    header[18] = (byte)file.Height;

    using var output = new MemoryStream();
    output.Write(header);
    var position = 0;
    while (position < file.PixelData.Length) {
      var (first, count1) = _TakeRun(file, ref position);
      var (second, count2) = _TakeRun(file, ref position);
      output.WriteByte((byte)((first << 4) | second));
      output.WriteByte(count1);
      output.WriteByte(count2);
    }
    return output.ToArray();
  }

  // Every archived PPR-style file (.yp, .ppr, .bdw) stores 4 here, presumably the bits per pixel.
  private static byte[] _FreshHeader() {
    var header = new byte[_HEADER_SIZE];
    header[_BITS_PER_PIXEL_OFFSET] = 4;
    return header;
  }

  private static (byte Color, byte Count) _TakeRun(YoungPicassoFile file, ref int position) {
    if (position >= file.PixelData.Length)
      return (0, 0);
    var color = _PixelAt(file, position++);
    byte count = 1;
    while (count < 255 && position < file.PixelData.Length && _PixelAt(file, position) == color) {
      ++count;
      ++position;
    }
    return (color, count);
  }

  private static byte _PixelAt(YoungPicassoFile file, int position)
    => file.PixelData[(file.Height - 1 - position / file.Width) * file.Width + position % file.Width];
}

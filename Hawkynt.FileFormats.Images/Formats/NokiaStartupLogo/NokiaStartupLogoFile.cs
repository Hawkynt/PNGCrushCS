using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.NokiaStartupLogo;

/// <summary>Nokia Startup Logo (NSL), an 84 by 48 monochrome bitmap in a FORM container.</summary>
/// <remarks>
/// Chunk lengths are unsigned big-endian 16-bit integers. The NSLD bitmap contains six
/// eight-row bands of 84 bytes each, with the top pixel in the least significant bit.
/// Other chunks are retained verbatim on file-to-file round trips.
/// Layout derived from Deark's nsl module; see the accompanying notice.
/// </remarks>
public readonly record struct NokiaStartupLogoFile
  : IImageFormatReader<NokiaStartupLogoFile>, IImageToRawImage<NokiaStartupLogoFile>,
    IImageFromRawImage<NokiaStartupLogoFile>, IImageFormatWriter<NokiaStartupLogoFile>,
    IImageInfoReader<NokiaStartupLogoFile> {

  private const int _WIDTH = 84;
  private const int _HEIGHT = 48;
  private const int _BITMAP_SIZE = _WIDTH * _HEIGHT / 8;
  private const int _CHUNK_HEADER_SIZE = 6;
  private static readonly byte[] _Palette = [255, 255, 255, 0, 0, 0];

  static string IImageFormatMetadata<NokiaStartupLogoFile>.PrimaryExtension => ".nsl";
  static string[] IImageFormatMetadata<NokiaStartupLogoFile>.FileExtensions => [".nsl"];
  static VideoMode[] IImageFormatMetadata<NokiaStartupLogoFile>.VideoModes => [
    new("Startup logo", [(_WIDTH, _HEIGHT)], [2]),
  ];
  static bool? IImageFormatMetadata<NokiaStartupLogoFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => _FindBitmap(header) >= 0;

  public int Width => _WIDTH;
  public int Height => _HEIGHT;

  /// <summary>One index per pixel in row order, zero for white and one for black.</summary>
  public byte[] PixelData { get; init; }

  // Keep the original chunk layout, including unknown ancillary data and padding.
  private byte[]? OriginalContainer { get; init; }

  private static int _FindBitmap(ReadOnlySpan<byte> data) {
    if (data.Length < _CHUNK_HEADER_SIZE || !data[..4].SequenceEqual("FORM"u8)
        || BinaryPrimitives.ReadUInt16BigEndian(data[4..]) != data.Length - _CHUNK_HEADER_SIZE)
      return -1;

    var bitmap = -1;
    for (var position = _CHUNK_HEADER_SIZE; position < data.Length;) {
      if (data.Length - position < _CHUNK_HEADER_SIZE)
        return -1;

      var id = data.Slice(position, 4);
      var length = (int)BinaryPrimitives.ReadUInt16BigEndian(data[(position + 4)..]);
      position += _CHUNK_HEADER_SIZE;
      var paddedLength = length + (length & 1);
      if (paddedLength > data.Length - position)
        return -1;

      if (id.SequenceEqual("NSLD"u8)) {
        if (bitmap >= 0 || length != _BITMAP_SIZE)
          return -1;
        bitmap = position;
      }

      position += paddedLength;
    }

    return bitmap;
  }

  /// <summary>Reads the fixed geometry without expanding the bitmap.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _FindBitmap(header) < 0 ? null : new ImageInfo(_WIDTH, _HEIGHT, 1, "Monochrome", "None");

  /// <summary>Parses an NSL container and expands its vertically packed bitmap.</summary>
  public static NokiaStartupLogoFile FromSpan(ReadOnlySpan<byte> data) {
    var offset = _FindBitmap(data);
    if (offset < 0)
      throw new InvalidDataException("Invalid NSL FORM container or missing 504-byte NSLD bitmap.");

    var pixels = new byte[_WIDTH * _HEIGHT];
    for (var band = 0; band < _HEIGHT / 8; ++band)
      for (var x = 0; x < _WIDTH; ++x) {
        var packed = data[offset + band * _WIDTH + x];
        for (var bit = 0; bit < 8; ++bit)
          pixels[(band * 8 + bit) * _WIDTH + x] = (byte)((packed >> bit) & 1);
      }

    return new() { PixelData = pixels, OriginalContainer = data.ToArray() };
  }

  public static RawImage ToRawImage(NokiaStartupLogoFile file) => new() {
    Width = _WIDTH,
    Height = _HEIGHT,
    Format = PixelFormat.Indexed8,
    PixelData = file.PixelData[..],
    Palette = _Palette[..],
    PaletteCount = 2,
  };

  public static NokiaStartupLogoFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width != _WIDTH || image.Height != _HEIGHT)
      image = image.SampleTo(_WIDTH, _HEIGHT);

    return new() { PixelData = BilevelRows.Threshold(image, setWhenDark: true) };
  }

  /// <summary>Writes a native NSL bitmap; preserves ancillary chunks when rewriting a decoded file.</summary>
  public static byte[] ToBytes(NokiaStartupLogoFile file) {
    if (file.PixelData is not { Length: _WIDTH * _HEIGHT })
      throw new ArgumentException("NSL requires exactly 84 by 48 pixel indices.", nameof(file));

    var result = file.OriginalContainer is { } original
      ? original[..]
      : new byte[2 * _CHUNK_HEADER_SIZE + _BITMAP_SIZE];

    if (file.OriginalContainer is null) {
      "FORM"u8.CopyTo(result);
      BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(4), (ushort)(result.Length - _CHUNK_HEADER_SIZE));
      "NSLD"u8.CopyTo(result.AsSpan(_CHUNK_HEADER_SIZE));
      BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(_CHUNK_HEADER_SIZE + 4), _BITMAP_SIZE);
    }

    var offset = _FindBitmap(result);
    for (var band = 0; band < _HEIGHT / 8; ++band)
      for (var x = 0; x < _WIDTH; ++x) {
        var packed = 0;
        for (var bit = 0; bit < 8; ++bit) {
          var index = file.PixelData[(band * 8 + bit) * _WIDTH + x];
          if (index > 1)
            throw new ArgumentException("NSL pixel indices must be zero or one.", nameof(file));
          packed |= index << bit;
        }
        result[offset + band * _WIDTH + x] = (byte)packed;
      }

    return result;
  }
}

using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DeskMatePaint;

/// <summary>Tandy DeskMate Paint picture, 312 by 176 EGA pixels, raw or byte-run encoded.</summary>
/// <remarks>Layout derived from Deark's deskmate_pnt module. The 22-byte header is retained on rewrites.</remarks>
public readonly record struct DeskMatePaintFile
  : IImageFormatReader<DeskMatePaintFile>, IImageToRawImage<DeskMatePaintFile>,
    IImageFromRawImage<DeskMatePaintFile>, IImageFormatWriter<DeskMatePaintFile>, IImageInfoReader<DeskMatePaintFile> {

  private const int _WIDTH = 312;
  private const int _HEIGHT = 176;
  private const int _HEADER_SIZE = 22;
  private const int _RASTER_SIZE = _WIDTH * _HEIGHT / 2;
  private static ReadOnlySpan<byte> _Magic => [0x13, (byte)'P', (byte)'N', (byte)'T'];
  private static readonly byte[] _Palette = VgaPalette.Default256[..48];

  static string IImageFormatMetadata<DeskMatePaintFile>.PrimaryExtension => ".pnt";
  static string[] IImageFormatMetadata<DeskMatePaintFile>.FileExtensions => [".pnt"];
  static VideoMode[] IImageFormatMetadata<DeskMatePaintFile>.VideoModes => [
    new("EGA", [(_WIDTH, _HEIGHT)], [16]),
  ];
  static bool? IImageFormatMetadata<DeskMatePaintFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => _TryHeader(header, out _);

  public int Width => _WIDTH;
  public int Height => _HEIGHT;
  public bool Compressed { get; init; }
  public byte[] PixelData { get; init; }
  private byte[]? OriginalHeader { get; init; }

  private static bool _TryHeader(ReadOnlySpan<byte> data, out bool compressed) {
    compressed = false;
    if (data.Length < _HEADER_SIZE || !data[..4].SequenceEqual(_Magic))
      return false;
    var body = data[_HEADER_SIZE..];
    if (body.Length == _RASTER_SIZE)
      return true;
    compressed = true;
    if ((body.Length & 1) != 0)
      return false;
    var remaining = _RASTER_SIZE;
    for (var at = 1; at < body.Length; at += 2) {
      remaining -= body[at];
      if (remaining < 0)
        return false;
    }
    return remaining == 0;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _TryHeader(header, out var compressed)
      ? new ImageInfo(_WIDTH, _HEIGHT, 4, "Indexed EGA", compressed ? "RLE" : "None") : null;

  public static DeskMatePaintFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_TryHeader(data, out var compressed))
      throw new InvalidDataException("Invalid DeskMate PNT signature or raster length.");
    var body = data[_HEADER_SIZE..];
    byte[] pixels;
    if (compressed) {
      var packed = new byte[_RASTER_SIZE];
      var position = 0;
      for (var at = 0; at < body.Length; at += 2) {
        var count = body[at + 1];
        packed.AsSpan(position, count).Fill(body[at]);
        position += count;
      }
      pixels = PackedRows.Unpack(packed, _WIDTH, _HEIGHT, 4);
    } else
      pixels = PackedRows.Unpack(body, _WIDTH, _HEIGHT, 4);

    return new() { PixelData = pixels, Compressed = compressed, OriginalHeader = data[.._HEADER_SIZE].ToArray() };
  }

  public static RawImage ToRawImage(DeskMatePaintFile file) => new() {
    Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Indexed8,
    PixelData = file.PixelData[..], Palette = _Palette[..], PaletteCount = 16,
  };

  public static DeskMatePaintFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width != _WIDTH || image.Height != _HEIGHT)
      image = image.SampleTo(_WIDTH, _HEIGHT);
    var indexed = image.EnsureIndexed(PixelFormat.Indexed8, _Palette);
    return new() { PixelData = indexed.PixelData[..], Compressed = true };
  }

  public static byte[] ToBytes(DeskMatePaintFile file) {
    if (file.PixelData is not { Length: _WIDTH * _HEIGHT })
      throw new ArgumentException("DeskMate requires exactly 312 by 176 indices.", nameof(file));
    foreach (var pixel in file.PixelData)
      if (pixel > 15)
        throw new ArgumentException("DeskMate indices must be between zero and fifteen.", nameof(file));
    var packed = PackedRows.Pack(file.PixelData, _WIDTH, _HEIGHT, 4);
    if (file.Compressed) {
      using var output = new MemoryStream();
      for (var at = 0; at < packed.Length;) {
        var value = packed[at];
        var count = 1;
        while (count < 255 && at + count < packed.Length && packed[at + count] == value)
          ++count;
        output.WriteByte(value);
        output.WriteByte((byte)count);
        at += count;
      }
      // An equal-length compressed stream is interpreted as raw; use the raw representation instead.
      if (output.Length < packed.Length)
        packed = output.ToArray();
    }
    var result = new byte[_HEADER_SIZE + packed.Length];
    if (file.OriginalHeader is { Length: _HEADER_SIZE } header)
      header.CopyTo(result, 0);
    _Magic.CopyTo(result);
    packed.CopyTo(result, _HEADER_SIZE);
    return result;
  }
}

using System;
using System.IO;
using FileFormat.Core;
using FileFormat.ZxPaintyOne;

namespace FileFormat.ZxPaintyOneRaw;

/// <summary>ZXpaintyONE v2 binary screen, with a HALT byte after each row.</summary>
[VerifiedBy(ConformanceOracle.Recoil2Png)]
public readonly record struct ZxPaintyOneRawFile
  : IImageFormatReader<ZxPaintyOneRawFile>, IImageToRawImage<ZxPaintyOneRawFile>,
    IImageFromRawImage<ZxPaintyOneRawFile>, IImageFormatWriter<ZxPaintyOneRawFile>,
    IImageInfoReader<ZxPaintyOneRawFile> {
  private const int _ROW_SIZE = Zx81Graphics.Columns + 1;
  private const int _SIZE = _ROW_SIZE * Zx81Graphics.Rows;

  static string IImageFormatMetadata<ZxPaintyOneRawFile>.PrimaryExtension => ".raw";
  static string[] IImageFormatMetadata<ZxPaintyOneRawFile>.FileExtensions => [".raw"];
  static VideoMode[] IImageFormatMetadata<ZxPaintyOneRawFile>.VideoModes => [
    new("ZX81", [(Zx81Graphics.Width, Zx81Graphics.Height)], [2])
  ];
  static bool? IImageFormatMetadata<ZxPaintyOneRawFile>.MatchesSignature(ReadOnlySpan<byte> header) => _IsScreen(header);

  public int Width => Zx81Graphics.Width;
  public int Height => Zx81Graphics.Height;
  public byte[] Screen { get; init; }

  private static bool _IsScreen(ReadOnlySpan<byte> data) {
    if (data.Length != _SIZE)
      return false;
    for (var y = 0; y < Zx81Graphics.Rows; ++y)
      if (data[y * _ROW_SIZE + Zx81Graphics.Columns] != 0x76)
        return false;
    return true;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _IsScreen(header) ? new ImageInfo(Zx81Graphics.Width, Zx81Graphics.Height, 1, "Monochrome", "None") : null;

  public static ZxPaintyOneRawFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_IsScreen(data))
      throw new InvalidDataException("ZX81 RAW requires 24 rows of 32 characters followed by 0x76.");
    var screen = new byte[Zx81Graphics.ScreenSize];
    for (var y = 0; y < Zx81Graphics.Rows; ++y)
      data.Slice(y * _ROW_SIZE, Zx81Graphics.Columns).CopyTo(screen.AsSpan(y * Zx81Graphics.Columns));
    return new() { Screen = screen };
  }

  public static RawImage ToRawImage(ZxPaintyOneRawFile file)
    => ZxPaintyOneFile.ToRawImage(new() { Screen = file.Screen });

  public static ZxPaintyOneRawFile FromRawImage(RawImage image)
    => new() { Screen = ZxPaintyOneFile.FromRawImage(image).Screen };

  public static byte[] ToBytes(ZxPaintyOneRawFile file) {
    if (file.Screen is not { Length: Zx81Graphics.ScreenSize })
      throw new ArgumentException("ZX81 RAW requires 768 character codes.", nameof(file));
    var data = new byte[_SIZE];
    for (var y = 0; y < Zx81Graphics.Rows; ++y) {
      file.Screen.AsSpan(y * Zx81Graphics.Columns, Zx81Graphics.Columns).CopyTo(data.AsSpan(y * _ROW_SIZE));
      data[y * _ROW_SIZE + Zx81Graphics.Columns] = 0x76;
    }
    return data;
  }
}

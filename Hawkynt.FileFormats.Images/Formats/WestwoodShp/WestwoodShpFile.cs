using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.WestwoodShp;

/// <summary>Which of Westwood's two SHP layouts a file uses.</summary>
public enum WestwoodShpVariant {
  /// <summary>Command &amp; Conquer (Tiberian Dawn), Sole Survivor and Red Alert: full-size frames, LCW and XOR-delta.</summary>
  TiberianDawn,
  /// <summary>Tiberian Sun and Red Alert 2: cropped frames, raw or RLE-zero.</summary>
  TiberianSun,
}

/// <summary>One frame: where its pixels sit on the canvas, and one palette index a pixel.</summary>
/// <param name="X">Left edge on the canvas; 0 for Tiberian Dawn frames.</param>
/// <param name="Y">Top edge on the canvas; 0 for Tiberian Dawn frames.</param>
/// <param name="Width">Pixels across; the canvas width for Tiberian Dawn frames.</param>
/// <param name="Height">Rows; the canvas height for Tiberian Dawn frames.</param>
/// <param name="Pixels">Palette indices, rows from the top; index 0 is transparent.</param>
/// <param name="RadarColor">Tiberian Sun only: the frame's minimap colour as 0x00BBGGRR (bytes R, G, B, 0 in the file).</param>
public sealed record WestwoodShpFrame(int X, int Y, int Width, int Height, byte[] Pixels, uint RadarColor = 0);

/// <summary>A Westwood SHP sprite of Command &amp; Conquer, Red Alert or Tiberian Sun (<c>.shp</c>).</summary>
/// <remarks>
/// Two layouts share the extension. Tiberian Dawn and Red Alert: a 14-byte header, an offset table
/// of frames + 2 entries, and every frame LCW-compressed or XOR-delta against an earlier one.
/// Tiberian Sun: an 8-byte header starting with a zero word, then a 24-byte record a frame, each
/// frame cropped and raw or RLE-zero. The palette is never in the file in practice; see SPEC.md.
/// </remarks>
public readonly record struct WestwoodShpFile
  : IImageFormatReader<WestwoodShpFile>, IImageToRawImage<WestwoodShpFile>, IImageFromRawImage<WestwoodShpFile>,
    IImageFormatWriter<WestwoodShpFile>, IMultiImageFileFormat<WestwoodShpFile>, IImageInfoReader<WestwoodShpFile> {

  /// <summary>The extension of a palette the reader looks for beside a sprite of the same name.</summary>
  public const string CompanionExtension = ".pal";

  static string IImageFormatMetadata<WestwoodShpFile>.PrimaryExtension => ".shp";
  static string[] IImageFormatMetadata<WestwoodShpFile>.FileExtensions => [".shp"];
  static FormatCapability IImageFormatMetadata<WestwoodShpFile>.Capabilities => FormatCapability.MultiImage;
  static WestwoodShpFile IImageFormatReader<WestwoodShpFile>.FromSpan(ReadOnlySpan<byte> data) => WestwoodShpReader.FromSpan(data);
  static WestwoodShpFile IImageFormatReader<WestwoodShpFile>.FromFile(FileInfo file) => WestwoodShpReader.FromFile(file);
  static byte[] IImageFormatWriter<WestwoodShpFile>.ToBytes(WestwoodShpFile file) => WestwoodShpWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<WestwoodShpFile>.VideoModes => [
    new("Default", [(new IntegerRange(1, ushort.MaxValue), new IntegerRange(1, ushort.MaxValue))], [256])
  ];

  /// <summary>Nothing in a header is a signature; only the whole offset table can say whether a file is one.</summary>
  static bool? IImageFormatMetadata<WestwoodShpFile>.MatchesContent(ReadOnlySpan<byte> data) => WestwoodShpReader.IsValid(data);

  public WestwoodShpVariant Variant { get; init; }

  /// <summary>The canvas every frame is drawn on.</summary>
  public int Width { get; init; }

  public int Height { get; init; }

  /// <summary>Tiberian Dawn's header position words, which the games ignore.</summary>
  public int XPos { get; init; }

  public int YPos { get; init; }

  public IReadOnlyList<WestwoodShpFrame> Frames { get; init; }

  /// <summary>256 colours as RGB, eight bits a component, or null when none was found for the file.</summary>
  public byte[]? Palette { get; init; }

  public static int ImageCount(WestwoodShpFile file) => file.Frames.Count;

  public static RawImage ToRawImage(WestwoodShpFile file) => ToRawImage(file, 0);

  /// <summary>One frame on the full canvas, index 0 transparent as the games draw it.</summary>
  /// <remarks>Without a palette the VGA power-on palette stands in; see SPEC.md.</remarks>
  public static RawImage ToRawImage(WestwoodShpFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Frames.Count);

    var frame = file.Frames[index];
    var canvas = new byte[file.Width * file.Height];
    for (var y = 0; y < frame.Height; ++y) {
      var cy = frame.Y + y;
      if (cy < 0 || cy >= file.Height)
        continue;

      var left = Math.Max(0, -frame.X);
      var right = Math.Min(frame.Width, file.Width - frame.X);
      if (right > left)
        frame.Pixels.AsSpan(y * frame.Width + left, right - left).CopyTo(canvas.AsSpan(cy * file.Width + frame.X + left));
    }

    var alpha = new byte[256];
    alpha.AsSpan(1).Fill(255);
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Indexed8,
      PixelData = canvas,
      Palette = file.Palette is { Length: 768 } palette ? palette[..] : VgaPalette.Default256[..],
      PaletteCount = 256,
      AlphaTable = alpha,
    };
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < 8)
      return null;

    var first = WestwoodShpReader.ReadUInt16(header, 0);
    if (first == 0)
      return new(WestwoodShpReader.ReadUInt16(header, 2), WestwoodShpReader.ReadUInt16(header, 4), 8, "Indexed8", "RLE-zero", WestwoodShpReader.ReadUInt16(header, 6));

    return header.Length < 14 ? null : new(WestwoodShpReader.ReadUInt16(header, 6), WestwoodShpReader.ReadUInt16(header, 8), 8, "Indexed8", "LCW", first);
  }

  /// <summary>A one-frame Tiberian Dawn sprite, reduced to 255 colours with index 0 left for transparency.</summary>
  /// <remarks>Pixels less than half opaque become index 0. The palette is written beside the file in the games' six bits a component.</remarks>
  public static WestwoodShpFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > ushort.MaxValue || image.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(image), "SHP dimensions must fit in unsigned 16-bit words.");

    var count = image.Width * image.Height;
    var bgra = image.ToBgra32();
    var quantized = ColorQuantizer.Quantize(bgra, count, 255);
    var palette = new byte[768];
    for (var i = 0; i < quantized.Count; ++i)
      for (var c = 0; c < 3; ++c)
        palette[(i + 1) * 3 + c] = WestwoodShpPalette.Expand((byte)(quantized.Palette[i * 3 + c] >> 2));

    var pixels = new byte[count];
    for (var i = 0; i < count; ++i)
      pixels[i] = bgra[i * 4 + 3] < 128 ? (byte)0 : (byte)(quantized.Indices[i] + 1);

    return new() {
      Variant = WestwoodShpVariant.TiberianDawn,
      Width = image.Width,
      Height = image.Height,
      Frames = [new(0, 0, image.Width, image.Height, pixels)],
      Palette = palette,
    };
  }

  /// <summary>Writes the palette as a 768-byte six-bit VGA palette of the sprite's own name.</summary>
  static void IImageFormatWriter<WestwoodShpFile>.WriteCompanions(WestwoodShpFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    if (file.Palette is not { Length: 768 } palette)
      return;

    File.WriteAllBytes(Path.ChangeExtension(target.FullName, CompanionExtension), WestwoodShpPalette.ToBytes(palette));
  }
}

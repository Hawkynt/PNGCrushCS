using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.FalloutFrm;

/// <summary>One stored frame: its size, its motion offset and one palette index a pixel.</summary>
/// <param name="Width">Pixels across.</param>
/// <param name="Height">Rows.</param>
/// <param name="OffsetX">The horizontal step from the previous frame of the animation.</param>
/// <param name="OffsetY">The vertical step from the previous frame of the animation.</param>
/// <param name="Pixels">Palette indices, rows from the top.</param>
public sealed record FalloutFrmFrame(int Width, int Height, short OffsetX, short OffsetY, byte[] Pixels);

/// <summary>A Fallout / Fallout 2 FRM sprite (<c>.frm</c>, and the single-rotation <c>.fr0</c>–<c>.fr5</c>).</summary>
/// <remarks>
/// A 62-byte big-endian header — version 4, frames a second, the action frame, frames per
/// rotation, a base offset for each of six rotations and each rotation's offset into the frame
/// area — then the frames, each a 12-byte record and one palette index a pixel. Rotations whose
/// offsets are equal share their frames. The palette lives outside the file, in <c>color.pal</c>
/// or a <c>.pal</c> of the same name; see SPEC.md.
/// </remarks>
public readonly record struct FalloutFrmFile
  : IImageFormatReader<FalloutFrmFile>, IImageToRawImage<FalloutFrmFile>, IImageFromRawImage<FalloutFrmFile>,
    IImageFormatWriter<FalloutFrmFile>, IMultiImageFileFormat<FalloutFrmFile>, IImageInfoReader<FalloutFrmFile> {

  /// <summary>The only version released art carries.</summary>
  public const uint SupportedVersion = 4;

  /// <summary>Bytes before the frame area.</summary>
  public const int HeaderSize = 0x3E;

  /// <summary>Bytes before each frame's pixels.</summary>
  public const int FrameHeaderSize = 12;

  /// <summary>Rotations a sprite can have.</summary>
  public const int RotationCount = 6;

  /// <summary>The extension of the palette the engine looks up under the sprite's own name.</summary>
  public const string CompanionExtension = ".pal";

  static string IImageFormatMetadata<FalloutFrmFile>.PrimaryExtension => ".frm";
  static string[] IImageFormatMetadata<FalloutFrmFile>.FileExtensions => [".frm", ".fr0", ".fr1", ".fr2", ".fr3", ".fr4", ".fr5"];
  static FormatCapability IImageFormatMetadata<FalloutFrmFile>.Capabilities => FormatCapability.MultiImage;
  static FalloutFrmFile IImageFormatReader<FalloutFrmFile>.FromSpan(ReadOnlySpan<byte> data) => FalloutFrmReader.FromSpan(data);
  static FalloutFrmFile IImageFormatReader<FalloutFrmFile>.FromFile(FileInfo file) => FalloutFrmReader.FromFile(file);
  static byte[] IImageFormatWriter<FalloutFrmFile>.ToBytes(FalloutFrmFile file) => FalloutFrmWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<FalloutFrmFile>.VideoModes => [
    new("Default", [(new IntegerRange(1, ushort.MaxValue), new IntegerRange(1, ushort.MaxValue))], [256])
  ];

  /// <summary>Nothing but the version word is a signature, so a header can only rule the format out.</summary>
  static bool? IImageFormatMetadata<FalloutFrmFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length < 4 || FalloutFrmReader.ReadUInt32(header, 0) == SupportedVersion ? null : false;

  /// <summary>Accepts a file only when the header and every frame it names are consistent with its length.</summary>
  static bool? IImageFormatMetadata<FalloutFrmFile>.MatchesContent(ReadOnlySpan<byte> data) => FalloutFrmReader.IsValid(data);

  /// <summary>The header's version, 4 in released art.</summary>
  public uint Version { get; init; }

  /// <summary>Animation speed; the engine plays 10 where this is 0.</summary>
  public int FramesPerSecond { get; init; }

  /// <summary>The frame the action of an animation happens on.</summary>
  public int ActionFrame { get; init; }

  /// <summary>Frames each stored rotation holds.</summary>
  public int FramesPerDirection { get; init; }

  /// <summary>The base horizontal offset of each of the six rotations.</summary>
  public short[] ShiftX { get; init; }

  /// <summary>The base vertical offset of each of the six rotations.</summary>
  public short[] ShiftY { get; init; }

  /// <summary>For each of the six rotations, which stored direction holds its frames.</summary>
  public int[] DirectionMap { get; init; }

  /// <summary>The stored frames, all of the first stored direction, then all of the next.</summary>
  public IReadOnlyList<FalloutFrmFrame> Frames { get; init; }

  /// <summary>256 colours as RGB, eight bits a component, or null when no palette was beside the file.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>How many directions hold frames of their own.</summary>
  public int StoredDirections => this.FramesPerDirection == 0 ? 0 : this.Frames.Count / this.FramesPerDirection;

  public static int ImageCount(FalloutFrmFile file) => file.Frames.Count;

  public static RawImage ToRawImage(FalloutFrmFile file) => ToRawImage(file, 0);

  /// <summary>One stored frame as indexed pixels, index 0 transparent as the engine's sprite blitters draw it.</summary>
  public static RawImage ToRawImage(FalloutFrmFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Frames.Count);

    var frame = file.Frames[index];
    var alpha = new byte[256];
    alpha.AsSpan(1).Fill(255);
    return new() {
      Width = frame.Width,
      Height = frame.Height,
      Format = PixelFormat.Indexed8,
      PixelData = frame.Pixels[..],
      Palette = file.Palette is { Length: 768 } palette ? palette[..] : _GrayRamp(),
      PaletteCount = 256,
      AlphaTable = alpha,
    };
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < HeaderSize + FrameHeaderSize || FalloutFrmReader.ReadUInt32(header, 0) != SupportedVersion)
      return null;

    var perDirection = FalloutFrmReader.ReadUInt16(header, 8);
    var first = HeaderSize + (long)FalloutFrmReader.ReadUInt32(header, 0x22);
    if (perDirection == 0 || first + FrameHeaderSize > header.Length)
      return null;

    var at = (int)first;
    var directions = 1;
    for (var r = 1; r < RotationCount; ++r)
      if (FalloutFrmReader.ReadUInt32(header, 0x22 + 4 * r) != FalloutFrmReader.ReadUInt32(header, 0x22 + 4 * (r - 1)))
        ++directions;

    return new(FalloutFrmReader.ReadUInt16(header, at), FalloutFrmReader.ReadUInt16(header, at + 2), 8, "Indexed8", "None", perDirection * directions);
  }

  /// <summary>A one-frame, one-rotation sprite of the picture, reduced to 255 colours with index 0 left for transparency.</summary>
  /// <remarks>
  /// Pixels less than half opaque become index 0. The palette is kept on the file, in the six bits a
  /// component the game's palettes hold, and written beside it under the sprite's name.
  /// </remarks>
  public static FalloutFrmFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > ushort.MaxValue || image.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(image), "FRM frame dimensions must fit in unsigned 16-bit words.");

    var count = image.Width * image.Height;
    var bgra = image.ToBgra32();
    var quantized = ColorQuantizer.Quantize(bgra, count, 255);
    var palette = new byte[768];
    for (var i = 0; i < quantized.Count; ++i)
      for (var c = 0; c < 3; ++c)
        palette[(i + 1) * 3 + c] = FalloutPalette.Expand((byte)(quantized.Palette[i * 3 + c] >> 2));

    var pixels = new byte[count];
    for (var i = 0; i < count; ++i)
      pixels[i] = bgra[i * 4 + 3] < 128 ? (byte)0 : (byte)(quantized.Indices[i] + 1);

    return new() {
      Version = SupportedVersion,
      FramesPerSecond = 10,
      FramesPerDirection = 1,
      ShiftX = new short[RotationCount],
      ShiftY = new short[RotationCount],
      DirectionMap = new int[RotationCount],
      Frames = [new(image.Width, image.Height, 0, 0, pixels)],
      Palette = palette,
    };
  }

  /// <summary>Writes the palette as a Fallout <c>.pal</c> of the sprite's own name, which the engine looks up for such art.</summary>
  static void IImageFormatWriter<FalloutFrmFile>.WriteCompanions(FalloutFrmFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    if (file.Palette is not { Length: 768 } palette)
      return;

    File.WriteAllBytes(Path.ChangeExtension(target.FullName, CompanionExtension), FalloutPalette.ToBytes(palette));
  }

  private static byte[] _GrayRamp() {
    var palette = new byte[768];
    for (var i = 0; i < 256; ++i)
      palette[i * 3] = palette[i * 3 + 1] = palette[i * 3 + 2] = (byte)i;

    return palette;
  }
}

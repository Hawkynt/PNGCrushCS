using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Nie;

namespace FileFormat.Nia;

/// <summary>A NIA animation (Wuffs "Naïve Image Formats"): a header, NIE frames each with a cumulative display duration, and a loop count.</summary>
/// <remarks>See SPEC.md. The pixel configuration is the NIE one; <see cref="NieConfiguration"/> parses both.</remarks>
[FormatMagicBytes([0x6E, 0xC3, 0xAF, 0x41])]
[FormatMimeType("image/x-nia")]
public readonly record struct NiaFile : IImageFormatReader<NiaFile>, IImageToRawImage<NiaFile>, IImageFromRawImage<NiaFile>,
  IImageFormatWriter<NiaFile>, IImageInfoReader<NiaFile>, IMultiImageFileFormat<NiaFile> {

  static string IImageFormatMetadata<NiaFile>.PrimaryExtension => ".nia";
  static string[] IImageFormatMetadata<NiaFile>.FileExtensions => [".nia"];
  static FormatCapability IImageFormatMetadata<NiaFile>.Capabilities => FormatCapability.MultiImage;
  static NiaFile IImageFormatReader<NiaFile>.FromSpan(ReadOnlySpan<byte> data) => NiaReader.FromSpan(data);
  static byte[] IImageFormatWriter<NiaFile>.ToBytes(NiaFile file) => NiaWriter.ToBytes(file);
  static ImageInfo? IImageInfoReader<NiaFile>.ReadImageInfo(ReadOnlySpan<byte> header) => NiaReader.ReadImageInfo(header);

  /// <summary>Flicks per second, the NII/NIA unit of time.</summary>
  public const long FlicksPerSecond = 705_600_000;

  public int Width { get; init; }
  public int Height { get; init; }
  public NiePixelConfig PixelConfig { get; init; }

  /// <summary>0 loops forever; otherwise the number of times the animation plays (the APNG meaning).</summary>
  public uint LoopCount { get; init; }

  public IReadOnlyList<NiaFrame> Frames { get; init; }

  public static int ImageCount(NiaFile file) => file.Frames.Count;

  public static RawImage ToRawImage(NiaFile file, int index)
    => NieFile.ToRawImage(file.Width, file.Height, file.PixelConfig, file.Frames[index].PixelData);

  /// <summary>The first frame; an animation of no frames has no picture to give.</summary>
  public static RawImage ToRawImage(NiaFile file)
    => file.Frames.Count > 0 ? ToRawImage(file, 0) : throw new InvalidOperationException("This NIA animation has no frames.");

  /// <summary>A one-frame animation with the degenerate-case convention: a nought duration and loop count.</summary>
  public static NiaFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var nie = NieFile.FromRawImage(image);
    return new() { Width = nie.Width, Height = nie.Height, PixelConfig = nie.PixelConfig, Frames = [new(0, nie.PixelData)] };
  }
}

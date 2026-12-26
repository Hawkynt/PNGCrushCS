using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.CameraRaw;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.Png;

namespace FileFormat.Lytro;

/// <summary>A Lytro light field package: the camera's raw light-field frame, Lytro Desktop's previews and focal stacks, and depth tables.</summary>
/// <remarks>
/// <para>
/// Pages, in order: the raw sensor frame developed to RGB (when the package holds one), each embedded
/// JPEG or PNG picture the table of contents names by <c>imageRef</c> (thumbnails, Desktop focal-stack
/// images), then each depth or confidence table as 32-bit float grey. The exact sensor samples are on
/// <see cref="Sensor"/>; the JSON documents are kept verbatim.
/// </para>
/// <para>
/// The light field itself is not resolved: no lenslet grid, white-image normalisation or refocusing.
/// H.264 blocks of images (Lytro Desktop 2 and later, <c>-stk.lfp</c>: refocus stacks and parallax
/// views) come last, one page per picture in output order, as 8-bit 4:2:0 frames.
/// </para>
/// </remarks>
[FormatMagicBytes([0x89, 0x4C, 0x46, 0x50, 0x0D, 0x0A, 0x1A, 0x0A])]
[FormatMimeType("image/x-lytro-lfp")]
public sealed class LytroFile :
  IImageFormatReader<LytroFile>, IImageToRawImage<LytroFile>,
  IImageInfoReader<LytroFile>, IMultiImageFileFormat<LytroFile> {

  static string IImageFormatMetadata<LytroFile>.PrimaryExtension => ".lfp";
  static string[] IImageFormatMetadata<LytroFile>.FileExtensions => [".lfp", ".lfr"];
  static FormatCapability IImageFormatMetadata<LytroFile>.Capabilities => FormatCapability.MultiImage;
  static LytroFile IImageFormatReader<LytroFile>.FromSpan(ReadOnlySpan<byte> data) => LytroReader.FromSpan(data);

  /// <summary>Every component in package order.</summary>
  public IReadOnlyList<LytroSection> Sections { get; init; } = [];

  /// <summary>The LFM table of contents, verbatim JSON.</summary>
  public string TableOfContents { get; init; } = "";

  /// <summary>The frame metadata (image size, packing, mosaic, levels, camera), verbatim JSON.</summary>
  public string? Metadata { get; init; }

  /// <summary>The private frame metadata (serial numbers), verbatim JSON.</summary>
  public string? PrivateMetadata { get; init; }

  /// <summary><c>camera.model</c> from the frame metadata, e.g. <c>F01</c> or <c>ILLUM</c>.</summary>
  public string? CameraModel { get; init; }

  /// <summary>The raw light-field frame, unscaled, with its mosaic, levels and white balance.</summary>
  public CameraRawSensor? Sensor { get; init; }

  /// <summary>The Illum's modulation (white) image, packed like the raw frame.</summary>
  public CameraRawSensor? WhiteImage { get; init; }

  /// <summary>The embedded JPEG and PNG pictures, encoded.</summary>
  public IReadOnlyList<byte[]> Previews { get; init; } = [];

  public IReadOnlyList<LytroDepthMap> DepthMaps { get; init; } = [];

  /// <summary>How many H.264 blocks of images (<c>blockOfImagesRef</c>) the package names.</summary>
  public int H264StackCount { get; init; }

  /// <summary>Lytro Desktop 2 blocks of images: refocus stacks and parallax views coded as H.264.</summary>
  public IReadOnlyList<LytroImageStack> Stacks { get; init; } = [];

  private readonly Dictionary<int, List<RawImage>> _decodedStacks = [];

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = LytroReader.Interpret(LytroReader.ReadSections(header, lenient: true), strict: false);
      var count = ImageCount(file);
      if (file.Sensor is { } sensor) {
        var (width, height) = SensorRenderer.OutputSize(sensor);
        return new(width, height, 24, "RGB (Bayer)", sensor.Codec, count);
      }

      return null;
    } catch (Exception exception) when (exception is System.IO.InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static int ImageCount(LytroFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var count = (file.Sensor != null ? 1 : 0) + file.Previews.Count + file.DepthMaps.Count;
    foreach (var stack in file.Stacks)
      count += stack.Images.Count;
    return count;
  }

  public static RawImage ToRawImage(LytroFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(LytroFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (index < 0 || index >= ImageCount(file))
      throw new ArgumentOutOfRangeException(nameof(index), index, $"Lytro package has {ImageCount(file)} pages.");

    if (file.Sensor is { } sensor) {
      if (index == 0) {
        var (width, height, rgb) = SensorRenderer.Render(sensor);
        return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
      }

      --index;
    }

    if (index < file.Previews.Count) {
      var picture = file.Previews[index];
      return picture[0] == 0xFF
        ? JpegFile.ToRawImage(JpegReader.FromBytes(picture))
        : PngFile.ToRawImage(PngReader.FromBytes(picture));
    }

    index -= file.Previews.Count;
    if (index >= file.DepthMaps.Count) {
      index -= file.DepthMaps.Count;
      for (var s = 0; s < file.Stacks.Count; ++s) {
        var stack = file.Stacks[s];
        if (index >= stack.Images.Count) {
          index -= stack.Images.Count;
          continue;
        }
        List<RawImage>? frames;
        lock (file._decodedStacks)
          if (!file._decodedStacks.TryGetValue(s, out frames)) {
            frames = LytroReader.DecodeStack(stack.Stream);
            if (frames.Count != stack.Images.Count)
              throw new System.IO.InvalidDataException($"Lytro block of images decodes to {frames.Count} pictures; its metadataArray lists {stack.Images.Count}.");
            file._decodedStacks.Add(s, frames);
          }
        return frames[index];
      }
    }

    var map = file.DepthMaps[index];
    var pixels = new byte[map.Values.Count * 4];
    for (var i = 0; i < map.Values.Count; ++i)
      BinaryPrimitives.WriteSingleLittleEndian(pixels.AsSpan(i * 4), map.Values[i]);

    return new() { Width = map.Width, Height = map.Height, Format = PixelFormat.GrayF32, PixelData = pixels };
  }
}

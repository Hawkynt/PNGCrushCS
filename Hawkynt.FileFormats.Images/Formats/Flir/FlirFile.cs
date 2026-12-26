using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.Png;

namespace FileFormat.Flir;

/// <summary>Where a FLIR file's FFF frames came from.</summary>
public enum FlirContainer {
  /// <summary>A bare FFF frame or a sequence of them (.fff, .seq, .csq).</summary>
  Fff,
  /// <summary>One FFF frame split across a JPEG's APP1 "FLIR" segments; the JPEG is the visual picture.</summary>
  RadiometricJpeg,
}

/// <summary>A FLIR radiometric thermal file: FFF frames of sixteen-bit sensor counts with their calibration, from a bare
/// FFF, a SEQ or CSQ sequence, or a radiometric JPEG.</summary>
/// <remarks>Images, in order: each frame's counts as sixteen-bit grey, then that frame's visual pictures — for a
/// radiometric JPEG the JPEG itself first, then JPEG or PNG pictures embedded in the frame. Read-only: counts and
/// calibration belong to the camera that measured them.</remarks>
[FormatMimeType("image/x-flir-fff")]
[FormatDetectionPriority(60)]
[VerifiedBy(ConformanceOracle.None)] // Reader only; no writer oracle.
public sealed class FlirFile : IImageFormatReader<FlirFile>, IImageToRawImage<FlirFile>, IMultiImageFileFormat<FlirFile>, IImageInfoReader<FlirFile> {

  static string IImageFormatMetadata<FlirFile>.PrimaryExtension => ".csq";
  // .seq stays SeqImage's on extension fallback; a FLIR sequence is known by its FFF header.
  static string[] IImageFormatMetadata<FlirFile>.FileExtensions => [".csq", ".fff"];
  static FormatCapability IImageFormatMetadata<FlirFile>.Capabilities => FormatCapability.MultiImage;
  static FlirFile IImageFormatReader<FlirFile>.FromSpan(ReadOnlySpan<byte> data) => FlirReader.FromSpan(data);

  /// <summary>An FFF header; nothing else is decided here.</summary>
  /// <remarks>A radiometric JPEG is not claimed: it is first of all a photo, which the JPEG reader shows and the JPEG
  /// optimizer keeps lossless. <see cref="FlirReader"/> reads its thermal frame when asked.</remarks>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => FlirReader.IsFff(header) ? true : null;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => FlirReader.ReadImageInfo(header);

  public IReadOnlyList<FlirFrame> Frames { get; init; } = [];
  public FlirContainer Container { get; init; }
  /// <summary>The whole radiometric JPEG, or empty for FFF containers.</summary>
  public byte[] Jpeg { get; init; } = [];

  public static int ImageCount(FlirFile file) => _Images(file).Count();

  public static RawImage ToRawImage(FlirFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(FlirFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    var entry = _Images(file).Skip(index).FirstOrDefault();
    if (index < 0 || entry.Frame is null)
      throw new ArgumentOutOfRangeException(nameof(index), index, $"FLIR file has {ImageCount(file)} images.");
    if (entry.Picture is not { } picture)
      return Counts(entry.Frame);
    return picture.Length >= 2 && picture[0] == 0xFF && picture[1] == 0xD8
      ? FlirReader._Embedded("JPEG", picture, static b => JpegFile.ToRawImage(JpegReader.FromSpan(b)))
      : FlirReader._Embedded("PNG", picture, static b => PngFile.ToRawImage(PngReader.FromSpan(b)));
  }

  /// <summary>A frame's counts as sixteen-bit grey (big-endian samples), unscaled.</summary>
  public static RawImage Counts(FlirFrame frame) {
    ArgumentNullException.ThrowIfNull(frame);
    var pixels = new byte[frame.Counts.Length * 2];
    for (var i = 0; i < frame.Counts.Length; ++i) {
      pixels[i * 2] = (byte)(frame.Counts[i] >> 8);
      pixels[i * 2 + 1] = (byte)frame.Counts[i];
    }

    return new() { Width = frame.Width, Height = frame.Height, Format = PixelFormat.Gray16, PixelData = pixels };
  }

  private static IEnumerable<(FlirFrame? Frame, byte[]? Picture)> _Images(FlirFile file) {
    for (var i = 0; i < file.Frames.Count; ++i) {
      var frame = file.Frames[i];
      yield return (frame, null);
      if (i == 0 && file.Container == FlirContainer.RadiometricJpeg && file.Jpeg.Length > 0)
        yield return (frame, file.Jpeg);
      foreach (var preview in frame.Previews)
        yield return (frame, preview);
    }
  }
}

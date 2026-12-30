using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Lottie;

/// <summary>A vector animation as Bodymovin exports it from After Effects: JSON, or a dotLottie package of several.</summary>
/// <remarks>
/// <para>
/// Each frame is one picture on a clear ground, drawn when it is asked for. A package gives the frames of all its
/// animations, one animation after the other. A frame that is nothing but one picture filling the canvas gives
/// that picture back, dot for dot. What a frame has and is not drawn is told by <see cref="NotDrawn"/>.
/// </para>
/// <para>
/// Pictures are written as PNG inside the animation, one frame each. A file that was read is written as it was.
/// </para>
/// </remarks>
[FormatMimeType("video/lottie+json", "application/zip+dotlottie")]
[VerifiedBy(ConformanceOracle.None)] // lottie-web in a browser drew what is written, but is none of the tools listed.
public sealed class LottieFile :
  IImageFormatReader<LottieFile>, IImageToRawImage<LottieFile>,
  IImageFromRawImage<LottieFile>, IImageFormatWriter<LottieFile>,
  IImageInfoReader<LottieFile>, IMultiImageFileFormat<LottieFile> {

  static string IImageFormatMetadata<LottieFile>.PrimaryExtension => ".lottie";
  static string[] IImageFormatMetadata<LottieFile>.FileExtensions => [".lottie", ".json"];
  static FormatCapability IImageFormatMetadata<LottieFile>.Capabilities => FormatCapability.MultiImage;
  static bool? IImageFormatMetadata<LottieFile>.MatchesSignature(ReadOnlySpan<byte> header) => LottieReader.HasSignature(header);
  static bool? IImageFormatMetadata<LottieFile>.MatchesContent(ReadOnlySpan<byte> data) => LottieReader.HasSignature(data);
  static LottieFile IImageFormatReader<LottieFile>.FromSpan(ReadOnlySpan<byte> data) => LottieReader.FromSpan(data);
  static byte[] IImageFormatWriter<LottieFile>.ToBytes(LottieFile file) => LottieWriter.ToBytes(file);

  /// <summary>How fast pictures follow each other if nothing else is said, in frames a second.</summary>
  public const double DefaultFrameRate = 10;

  private readonly List<LottieAnimation> _animations;

  internal LottieFile(LottieKind kind, List<LottieAnimation> animations, byte[] data) => (this.Kind, this._animations, this.Data) = (kind, animations, data);

  /// <summary>How the animation is packed.</summary>
  public LottieKind Kind { get; }

  /// <summary>The file itself.</summary>
  internal byte[] Data { get; }

  /// <summary>The width of the canvas of the first animation.</summary>
  public int Width => this._animations[0].Width;

  /// <summary>The height of the canvas of the first animation.</summary>
  public int Height => this._animations[0].Height;

  /// <summary>How many frames of the first animation follow each other in a second.</summary>
  public double FrameRate => this._animations[0].FrameRate;

  /// <summary>How many animations there are.</summary>
  public int AnimationCount => this._animations.Count;

  /// <summary>The name, author and frame rate of the first animation.</summary>
  public IReadOnlyList<TextMetadataEntry> Texts => this._animations[0].Texts;

  private (LottieAnimation Animation, int Frame) _At(int index) {
    var frame = index;
    if (frame >= 0)
      foreach (var animation in this._animations) {
        if (frame < animation.FrameCount)
          return (animation, frame);
        frame -= animation.FrameCount;
      }

    throw new ArgumentOutOfRangeException(nameof(index), index, $"There are {ImageCount(this)} frames.");
  }

  /// <summary>The kinds of things in a frame that its picture lacks; none where everything is drawn.</summary>
  /// <param name="index">Which frame, counting from nought.</param>
  public IReadOnlyCollection<string> NotDrawn(int index = 0) => this._Draw(index).NotDrawn;

  private (RawImage Picture, IReadOnlyCollection<string> NotDrawn) _Draw(int index) {
    var (animation, frame) = this._At(index);

    // Pictures and curves are made ready when they are first needed.
    lock (this._animations)
      return LottieRenderer.WholePicture(animation, frame) is { } whole ? (whole, []) : LottieRenderer.Render(animation, frame);
  }

  public static int ImageCount(LottieFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return (int)Math.Min(int.MaxValue, file._animations.Sum(static animation => (long)animation.FrameCount));
  }

  public static RawImage ToRawImage(LottieFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(LottieFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    var picture = file._Draw(index).Picture;

    // What the picture says about itself goes before what the animation says.
    var own = picture.Metadata ?? new();
    var texts = file._At(index).Animation.Texts.Where(text => own.TextEntries.All(entry => entry.Keyword != text.Keyword)).ToArray();
    return new() {
      Width = picture.Width,
      Height = picture.Height,
      Format = picture.Format,
      PixelData = picture.PixelData,
      Palette = picture.Palette,
      PaletteCount = picture.PaletteCount,
      AlphaTable = picture.AlphaTable,
      Metadata = new() {
        Exif = own.Exif,
        XmpPacket = own.XmpPacket,
        Iptc = own.Iptc,
        IccProfile = own.IccProfile,
        IccProfileName = own.IccProfileName,
        DpiX = own.DpiX,
        DpiY = own.DpiY,
        TextEntries = [.. own.TextEntries, .. texts]
      }
    };
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = LottieReader.FromSpan(header);
      return new(file.Width, file.Height, 32, nameof(PixelFormat.Rgba32), file.Kind == LottieKind.Package ? "Deflate" : "none", ImageCount(file));
    } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  static LottieFile IImageFromRawImage<LottieFile>.FromRawImage(RawImage image, string extension) => FromRawImage(image, extension);

  /// <summary>Makes a package (<c>.lottie</c>) of one frame that is the picture.</summary>
  public static LottieFile FromRawImage(RawImage image) => FromRawImages([image]);

  /// <summary>Makes an animation of one frame that is the picture, of the kind a file extension names.</summary>
  public static LottieFile FromRawImage(RawImage image, string extension) {
    ArgumentException.ThrowIfNullOrWhiteSpace(extension);
    return FromRawImages([image], extension.ToLowerInvariant() switch {
      ".lottie" => LottieKind.Package,
      ".json" => LottieKind.Json,
      _ => throw new ArgumentException($"No kind of animation has the extension '{extension}'.", nameof(extension))
    });
  }

  /// <summary>Makes an animation with one frame for every picture.</summary>
  /// <param name="images">The frames. Smaller ones stand in the upper left corner of a canvas that has room for all.</param>
  /// <param name="kind">How it is packed.</param>
  /// <param name="frameRate">How many frames follow each other in a second.</param>
  /// <remarks>Title, author and description are taken from the first picture.</remarks>
  public static LottieFile FromRawImages(IReadOnlyList<RawImage> images, LottieKind kind = LottieKind.Package, double frameRate = DefaultFrameRate) {
    ArgumentNullException.ThrowIfNull(images);
    if (images.Count == 0)
      throw new ArgumentException("An animation has at least one frame.", nameof(images));
    if (!(frameRate > 0 && double.IsFinite(frameRate)))
      throw new ArgumentOutOfRangeException(nameof(frameRate), frameRate, "Frames have to follow each other.");

    foreach (var image in images) {
      ArgumentNullException.ThrowIfNull(image, nameof(images));
      if (image.Width <= 0 || image.Height <= 0 || !image.HasEnoughPixelData)
        throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels cannot be written, or its pixels are missing.", nameof(images));
    }

    return LottieReader.FromBytes(LottieWriter.Assemble(images, kind, frameRate));
  }
}

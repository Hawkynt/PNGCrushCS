using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Basis;

/// <summary>In-memory representation of a Basis Universal (.basis) supercompressed GPU texture.</summary>
/// <remarks>
/// Binomial's container for ETC1S (BasisLZ codebooks) and UASTC blocks, transcodable to every GPU
/// format at load time. Reading decodes every slice to RGBA: ETC1S (with its alpha slices and video
/// P-frames), UASTC LDR 4x4, UASTC HDR 4x4 and ASTC HDR 6x6 (to half floats) and plain ASTC LDR
/// 4x4..12x12. The basisu 2.x supercompressed streams — UASTC HDR 6x6 intermediate, XUASTC LDR and
/// XUBC7 — are refused by name. Writing produces UASTC LDR 4x4 (the default) or ETC1S.
/// <para/>
/// Every image of the file — a 2D picture, an array layer, a cubemap face or a video frame — and every
/// mip level of each is one entry of <see cref="IMultiImageFileFormat{TSelf}"/>, image-major.
/// </remarks>
[FormatMagicBytes([0x73, 0x42])]
[FormatMimeType("image/x-basis")]
[VerifiedBy(ConformanceOracle.Basisu)]
public readonly record struct BasisFile()
  : IImageFormatReader<BasisFile>, IImageToRawImage<BasisFile>, IImageFromRawImage<BasisFile>,
    IImageFormatWriter<BasisFile>, IImageInfoReader<BasisFile>, IMultiImageFileFormat<BasisFile> {

  static string IImageFormatMetadata<BasisFile>.PrimaryExtension => ".basis";
  static string[] IImageFormatMetadata<BasisFile>.FileExtensions => [".basis"];
  static BasisFile IImageFormatReader<BasisFile>.FromSpan(ReadOnlySpan<byte> data) => BasisReader.FromSpan(data);
  static byte[] IImageFormatWriter<BasisFile>.ToBytes(BasisFile file) => BasisWriter.ToBytes(file);
  static bool? IImageFormatMetadata<BasisFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length < 6 ? null : BasisReader.HasSignature(header);
  static FormatCapability IImageFormatMetadata<BasisFile>.Capabilities => FormatCapability.MultiImage;

  /// <summary>What the blocks are; decides the encoder when writing.</summary>
  public BasisTextureFormat Format { get; init; } = BasisTextureFormat.UastcLdr4x4;
  public BasisTextureType TextureType { get; init; } = BasisTextureType.Texture2D;
  public bool Srgb { get; init; } = true;
  public bool YFlipped { get; init; }
  public int MicrosecondsPerFrame { get; init; }
  public uint UserData0 { get; init; }
  public uint UserData1 { get; init; }
  public IReadOnlyList<BasisImage> Images { get; init; } = [];
  public IReadOnlyList<BasisKeyValue> KeyValues { get; init; } = [];

  /// <summary>Width of the first image's largest level.</summary>
  public int Width => this.Images.Count > 0 ? this.Images[0].Levels[0].Width : 0;

  /// <summary>Height of the first image's largest level.</summary>
  public int Height => this.Images.Count > 0 ? this.Images[0].Levels[0].Height : 0;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (h, slices) = BasisReader.ReadStructure(header, verifyDataCrc: false);
      var first = slices.Where(static s => s.ImageIndex == 0 && s.LevelIndex == 0).Cast<BasisSliceDescriptor?>().FirstOrDefault();
      if (first is not { } slice)
        return null;
      var format = (BasisTextureFormat)h.TextureFormat;
      var hdr = BasisPayload.IsHdr(format);
      // Only ETC1S keeps alpha in slices of its own; a UASTC or ASTC slice flagged alpha is a whole image.
      var count = format == BasisTextureFormat.Etc1s ? slices.Count(static s => !s.IsAlpha) : slices.Length;
      return new ImageInfo(slice.OriginalWidth, slice.OriginalHeight, hdr ? 64 : 32, hdr ? "RGBA half float" : "RGBA", format.ToString(), count);
    } catch (Exception) {
      return null;
    }
  }

  public static int ImageCount(BasisFile file) => file.Images.Sum(static image => image.Levels.Length);

  public static RawImage ToRawImage(BasisFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(BasisFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    foreach (var image in file.Images) {
      if (index < image.Levels.Length)
        return _ToRaw(image.Levels[index]);
      index -= image.Levels.Length;
    }

    throw new ArgumentOutOfRangeException(nameof(index), "The Basis file has fewer images and levels than that.");
  }

  private static RawImage _ToRaw(BasisLevel level) => level.IsHdr
    ? new RawImage { Width = level.Width, Height = level.Height, Format = PixelFormat.RgbaF16, PixelData = level.RgbaHalf![..] }
    : new RawImage { Width = level.Width, Height = level.Height, Format = PixelFormat.Rgba32, PixelData = level.Rgba![..] };

  /// <summary>Creates a single-image UASTC LDR 4x4 file from any picture.</summary>
  public static BasisFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var level = new BasisLevel { Width = image.Width, Height = image.Height, Rgba = image.ToRgba32() };
    return new BasisFile { Images = [new BasisImage { Levels = [level] }] };
  }
}

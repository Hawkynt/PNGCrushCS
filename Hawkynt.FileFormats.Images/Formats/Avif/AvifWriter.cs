using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Avif.Codec;

namespace FileFormat.Avif;

/// <summary>Assembles AVIF file bytes from an <see cref="AvifFile"/>.</summary>
/// <remarks>
/// Every picture is coded as a lossless AV1 key frame, its alpha as a second, monochrome one. A still
/// is the primary item of the file's <c>meta</c> box, described by <c>av1C</c>, <c>ispe</c>,
/// <c>pixi</c> and <c>colr</c>; a sequence has its frames in a track and the first of them as the
/// primary item too. Everything about that structure is load-bearing — a file missing <c>av1C</c> is
/// not AVIF, whatever its extension says, and no other reader will open it.
/// </remarks>
public static partial class AvifWriter {

  /// <summary>A run of bytes of the media data: where it starts there, and its length.</summary>
  private readonly record struct _Extent(int Offset, int Length);

  /// <summary>Everything the boxes describe, with extents relative to the start of the media data.</summary>
  private sealed record _Content(
    int Width,
    int Height,
    IReadOnlyList<_Extent> Colour,
    IReadOnlyList<_Extent> Alpha,
    _Extent? Exif,
    _Extent? Xmp,
    byte[]? IccProfile
  );

  public static byte[] ToBytes(AvifFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var isSequence = file.Frames?.Count is > 0;
    IReadOnlyList<AvifFrame> pictures = isSequence
      ? file.Frames!
      : [new() { Width = file.Width, Height = file.Height, PixelData = file.PixelData, HasAlpha = file.HasAlpha }];
    if (file.PlayCount is < 0)
      throw new ArgumentOutOfRangeException(nameof(file), "AVIF: a sequence cannot play a negative number of times.");

    var media = new List<byte>();
    var content = _Encode(pictures, file, media);

    // Items and samples are located by absolute file offsets, which are known only once the boxes in
    // front of the media data have their size; the offsets do not change that size.
    var head = _BuildHead(content, 0);
    head = _BuildHead(content, checked((uint)(head.Length + IsoBmffBox.HeaderSize)));
    if ((long)head.Length + IsoBmffBox.HeaderSize + media.Count > int.MaxValue)
      throw new NotSupportedException("AVIF: the file would be larger than 2 GiB.");

    return [.. head, .. IsoBmffBox.BuildBox(IsoBmffBox.Mdat, [.. media])];

    byte[] _BuildHead(_Content described, uint mediaOffset) => [
      .. _BuildFtypBox(isSequence),
      .. _BuildMetaBox(described, mediaOffset),
      .. isSequence ? _BuildMoovBox(described, pictures, file.PlayCount, mediaOffset) : [],
    ];
  }

  /// <summary>Codes the pictures into the media data, colour first, then alpha, then the metadata.</summary>
  private static _Content _Encode(IReadOnlyList<AvifFrame> pictures, AvifFile file, List<byte> media) {
    var (width, height) = (pictures[0].Width, pictures[0].Height);
    if (width <= 0 || height <= 0)
      throw new ArgumentException("AVIF: the picture must have a positive size.", nameof(file));

    var colour = new List<_Extent>(pictures.Count);
    foreach (var picture in pictures) {
      if (picture.Width != width || picture.Height != height)
        throw new NotSupportedException(
          $"AVIF: every frame of an image sequence must be {width}x{height}; one is {picture.Width}x{picture.Height}.");

      var expected = checked(width * height * (picture.HasAlpha ? 4 : 3));
      if ((picture.PixelData?.Length ?? 0) < expected)
        throw new ArgumentException(
          $"AVIF: the pixel buffer holds {picture.PixelData?.Length ?? 0} bytes, which is short of the {expected} a "
          + $"{width}x{height} picture needs.", nameof(file));

      colour.Add(_Append(media, Av1StillPictureEncoder.Encode(_Channels(picture, 0, 3), width, height)));
    }

    // Alpha is a track of its own with as many samples, so one frame that has it gives it to all.
    var alpha = new List<_Extent>();
    if (pictures.Any(p => p.HasAlpha))
      foreach (var picture in pictures)
        alpha.Add(_Append(media, Av1StillPictureEncoder.EncodeMonochrome(_Channels(picture, 3, 1), width, height)));

    return new(
      width, height, colour, alpha,
      // The Exif item starts with the distance to its TIFF header, which follows at once.
      file.Exif is { Length: > 0 } exif ? _Append(media, [0, 0, 0, 0, .. exif]) : null,
      file.Xmp is { Length: > 0 } xmp ? _Append(media, xmp) : null,
      file.IccProfile is { Length: > 0 } ? file.IccProfile : null);
  }

  private static _Extent _Append(List<byte> media, byte[] data) {
    var extent = new _Extent(media.Count, data.Length);
    media.AddRange(data);
    return extent;
  }

  /// <summary>Some channels of a picture, interleaved; the alpha of a picture without one is opaque.</summary>
  private static byte[] _Channels(AvifFrame picture, int first, int count) {
    var bytesPerPixel = picture.HasAlpha ? 4 : 3;
    if (first == 0 && count == bytesPerPixel)
      return picture.PixelData;

    var result = new byte[picture.Width * picture.Height * count];
    for (var i = 0; i < picture.Width * picture.Height; ++i)
      for (var c = 0; c < count; ++c)
        result[i * count + c] = first + c < bytesPerPixel ? picture.PixelData[i * bytesPerPixel + first + c] : (byte)255;

    return result;
  }

  private static byte[] _BuildFtypBox(bool isSequence) {
    // Major brand, minor version 0, then the brands a reader may rely on. "mif1" and "miaf" say the
    // file follows the image-item structure, "msf1" the same for sequences; "av01" that the codec is AV1.
    string[] brands = isSequence ? ["avis", "avif", "msf1", "iso8", "mif1", "miaf"] : ["avif", "mif1", "miaf", "av01"];
    return IsoBmffBox.BuildBox(IsoBmffBox.Ftyp, [.. _FourCc(brands[0]), 0, 0, 0, 0, .. brands.SelectMany(_FourCc)]);
  }
}

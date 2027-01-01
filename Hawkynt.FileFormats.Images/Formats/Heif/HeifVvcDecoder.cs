using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.H265;
using FileFormat.Codecs.H266;
using FileFormat.Core;

namespace FileFormat.Heif;

/// <summary>Decodes the H.266 pictures of HEIF items and image sequences.</summary>
internal sealed class HeifVvcDecoder {

  /// <summary>What neither container nor stream describes: sRGB as full-range BT.601, as libheif reads it and Nokia's thumbnails are coded.</summary>
  private static readonly RawImageColorInfo _UNDESCRIBED = RawImageColorInfo.FromCodePoints(1, 13, 6, true);

  private readonly H266DecoderConfiguration _configuration;
  private readonly H266Decoder _decoder = new();

  /// <param name="property">The payload of a vvcC box, its version and flags included.</param>
  internal HeifVvcDecoder(ReadOnlySpan<byte> property) {
    if (property.Length < 4)
      throw new InvalidDataException("HEIF: the vvcC property is shorter than its version and flags.");
    if (property[0] != 0)
      throw new NotSupportedException($"HEIF: version {property[0]} of the vvcC property is not known.");

    this._configuration = H266DecoderConfiguration.Read(property[4..]);
    this._decoder.Decode(this._configuration.Units);
  }

  /// <summary>Decodes the one picture of an item.</summary>
  internal static H266Picture DecodeItem(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> property) {
    var decoder = new HeifVvcDecoder(property);
    decoder.Decode(payload);
    decoder.Flush();
    if (!decoder.TryTakePicture(out var picture))
      throw new InvalidDataException("HEIF: the H.266 image item contains no coded picture.");
    if (decoder.TryTakePicture(out _))
      throw new InvalidDataException("HEIF: one coded image item contains more than one H.266 picture.");

    return picture;
  }

  /// <summary>Decodes one access unit, which may complete any number of pictures.</summary>
  internal void Decode(ReadOnlySpan<byte> sample) => this._decoder.Decode(H266NalUnit.SplitLengthPrefixed(sample, this._configuration.LengthSize));

  internal void Flush() => this._decoder.Flush();

  /// <summary>Takes the next picture in output order; of several layers only the highest one that is put out counts.</summary>
  internal bool TryTakePicture(out H266Picture picture) {
    while (this._decoder.TryTakePicture(out picture))
      if (this._decoder.HighestOutputLayer < 0 || picture.LayerId == this._decoder.HighestOutputLayer)
        return true;

    return false;
  }

  /// <param name="containerColour">What the container says of the colours; it outranks the stream.</param>
  /// <param name="isWholePicture">Whether to show what lies outside the conformance window too.</param>
  internal static RawImage ToRgb24(H266Picture picture, RawImageColorInfo? containerColour, bool isWholePicture = false) {
    var sps = picture.Sps;
    var crop = isWholePicture ? default : picture.Pps.Cropping;
    var width = picture.Widths[0] - crop.Left - crop.Right;
    var height = picture.Heights[0] - crop.Top - crop.Bottom;
    var isGrey = picture.Planes.Length == 1;
    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Rgb24,
      PixelData = H265ColorConversion.ToRgb24(
        picture.Planes[0], picture.Widths[0],
        isGrey ? [] : picture.Planes[1], isGrey ? [] : picture.Planes[2], isGrey ? 0 : picture.Widths[1], sps.ShiftX, sps.ShiftY,
        crop.Left, crop.Top, width, height, sps.BitDepth, sps.BitDepth,
        containerColour ?? (sps.HasColourDescription
          ? RawImageColorInfo.FromCodePoints(sps.ColourPrimaries, sps.Transfer, sps.Matrix, sps.IsFullRange)
          : _UNDESCRIBED)),
    };
  }
}

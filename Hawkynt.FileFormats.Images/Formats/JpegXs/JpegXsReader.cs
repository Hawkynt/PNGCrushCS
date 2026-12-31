using System;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.JpegXs;

/// <summary>Reads JPEG XS pictures, bare codestreams and <c>.jxs</c> files alike.</summary>
public static class JpegXsReader {

  /// <summary>What a picture without a colour description is taken for: the range most encoders are fed.</summary>
  internal static RawImageColorInfo DefaultYCbCr { get; } = new() { Range = RawColorRange.Full, Matrix = RawMatrixCoefficients.Bt709 };

  public static JpegXsFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("JPEG XS file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static JpegXsFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static JpegXsFile FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  /// <summary>Whether data starts like a JPEG XS codestream or file.</summary>
  public static bool? MatchesHeader(ReadOnlySpan<byte> header) {
    if (JpegXsBoxes.Match(header))
      return true;
    if (header is not [0xFF, 0x10, 0xFF, 0x50, 0, var length and >= 2 and <= 32, ..])
      return false;

    // The picture header has to follow the capabilities.
    var next = 4 + length;
    return header.Length < next + 2 ? null : header[next] == 0xFF && header[next + 1] == 0x12;
  }

  /// <summary>Reads size and layout without decoding.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> data) {
    try {
      var boxes = JpegXsBoxes.Match(data) ? JpegXsBoxes.Parse(data, true) : null;
      if (boxes is { Codestream.Start: < 0 })
        return boxes.Width > 0 && boxes.Height > 0 ? new(boxes.Width, boxes.Height, 0, null, "JPEG XS") : null;

      var header = JpegXsHeader.Parse(boxes == null ? data : data.Slice(boxes.Codestream.Start, boxes.Codestream.Length));
      var model = Model(header, _NamesRgb(boxes));
      var scale = model == JpegXsColorModel.Bayer ? 2 : 1;
      var samples = header.Components.Sum(component => (double)component.BitDepth / (component.SubsamplingX * component.SubsamplingY));
      return new(header.Width * scale, header.Height * scale, (int)Math.Round(samples / (scale * scale)), _Mode(header, model),
        header.FractionBits == 0 ? "JPEG XS, lossless" : "JPEG XS");
    } catch (InvalidDataException) {
      return null;
    } catch (NotSupportedException) {
      return null;
    }
  }

  private static string _Mode(JpegXsHeader header, JpegXsColorModel model) {
    if (model != JpegXsColorModel.YCbCr)
      return model + (header.Components.Length == 4 && model == JpegXsColorModel.Rgb ? "A" : "");

    var chroma = header.Components[1];
    var sampling = (chroma.SubsamplingX, chroma.SubsamplingY) switch { (1, 1) => "4:4:4", (2, 1) => "4:2:2", _ => "4:2:0" };
    return "YCbCr " + sampling + (header.Components.Length == 4 ? " with alpha" : "");
  }

  /// <exception cref="InvalidDataException">The data is no JPEG XS picture, damaged or cut off.</exception>
  /// <exception cref="NotSupportedException">The picture depends on another one or is the first of a film, or has more components than a picture has colours.</exception>
  public static JpegXsFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var boxes = JpegXsBoxes.Match(data) ? JpegXsBoxes.Parse(data) : null;
    var codestream = boxes == null ? data : data.AsMemory(boxes.Codestream.Start, boxes.Codestream.Length);
    var header = JpegXsHeader.Parse(codestream.Span);
    var model = Model(header, _NamesRgb(boxes));
    if (boxes == null && MatchesHeader(codestream.Span[JpegXsDecoder.Measure(codestream.Span, header)..]) == true)
      throw new NotSupportedException("Several JPEG XS codestreams in a row are a film, which the video formats read, and not a picture.");

    var color = boxes?.CodePoints is { } points
      ? RawImageColorInfo.FromCodePoints(points.Primaries, points.Transfer, points.Matrix, points.FullRange)
      : null;
    return Picture(header, model, color, JpegXsDecoder.Decode(codestream, header)) with {
      IsPremultiplied = boxes?.Premultiplied == true && header.Components.Length == 4 && model != JpegXsColorModel.Bayer,
      Exif = boxes?.Exif,
      Xmp = boxes?.Xmp,
      OtherBoxes = boxes?.Others,
    };
  }

  /// <summary>Puts decoded planes together with what is known of them.</summary>
  internal static JpegXsFile Picture(JpegXsHeader header, JpegXsColorModel model, RawImageColorInfo? color, ushort[][] planes) {
    var bayer = model == JpegXsColorModel.Bayer;
    if (model == JpegXsColorModel.YCbCr)
      color = color == null || color.Matrix is RawMatrixCoefficients.Unspecified or RawMatrixCoefficients.Identity
        ? (color ?? DefaultYCbCr) with { Matrix = DefaultYCbCr.Matrix }
        : color;

    return new() {
      Width = bayer ? 2 * header.Width : header.Width,
      Height = bayer ? 2 * header.Height : header.Height,
      ColorModel = model,
      Components = header.Components,
      Planes = planes,
      BayerPattern = bayer ? JpegXsColor.Pattern(header.Registration!) : null,
      ColorInfo = color,
      Comments = header.Comments,
    };
  }

  private static bool _NamesRgb(JpegXsBoxes? boxes)
    => boxes != null && (boxes.CodePoints is { Matrix: 0 } || boxes.CodePoints == null && boxes.NamesRgb);

  /// <summary>Works out what the components mean, for which a codestream may need a word from outside.</summary>
  internal static JpegXsColorModel Model(JpegXsHeader header, bool namesRgb)
    => KnownModel(header) ?? (namesRgb ? JpegXsColorModel.Rgb : JpegXsColorModel.YCbCr);

  /// <summary>What the components mean, or null where the codestream leaves open if they are R, G, B or Y, Cb, Cr.</summary>
  internal static JpegXsColorModel? KnownModel(JpegXsHeader header) {
    var components = header.Components;
    switch (header.ColorTransform) {
      case JpegXsColorTransform.StarTetrix:
        return JpegXsColorModel.Bayer;
      case JpegXsColorTransform.Reversible when components.Length <= 4:
        return JpegXsColorModel.Rgb;
    }

    switch (components.Length) {
      case 1:
        return JpegXsColorModel.Gray;
      case 3 or 4:
        break;
      default:
        throw new NotSupportedException($"JPEG XS pictures of {components.Length} components have no defined colours.");
    }

    var full = true;
    for (var i = 0; i < components.Length; ++i)
      full &= components[i] is { SubsamplingX: 1, SubsamplingY: 1 };
    if (components[1].SubsamplingX != components[2].SubsamplingX || components[1].SubsamplingY != components[2].SubsamplingY
      || components.Length == 4 && components[3] is not { SubsamplingX: 1, SubsamplingY: 1 })
      throw new NotSupportedException("JPEG XS pictures whose components are sub-sampled unevenly have no defined colours.");

    if (!full)
      return JpegXsColorModel.YCbCr;
    if (components.Length == 4 && header.Registration is { } registration && registration.AsSpan().ContainsAnyExcept((ushort)0))
      return JpegXsColorModel.Bayer;
    return null;
  }
}

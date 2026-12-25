using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using FileFormat.CameraRaw;
using FileFormat.Core;
using FileFormat.Dng;

namespace FileFormat.SinarSti;

/// <summary>A Sinar raw capture (<c>.sti</c>) from CaptureShop: a TIFF whose CFA directory holds one or four 16-bit exposures.</summary>
/// <remarks>
/// IFD0 is an RGB preview; the CFA directory stores the sensor as one tile (one-shot) or four tiles,
/// one full frame per exposure (four-shot: the back moves the sensor by one photosite between shots so
/// every pixel is seen through every filter colour). Pages: for a one-shot file the mosaic; for a
/// four-shot file the merged full-colour picture, then each exposure's mosaic. White balance comes
/// from the <c>Neutral</c> line of Sinar's private text tags. Read-only: the issue puts the writer out
/// of scope. CaptureShop's <c>.cs1</c> (PSD-based) is not read. See SPEC.md.
/// </remarks>
[FormatDetectionPriority(20)]
[FormatMimeType("image/x-sinar-sti")]
public sealed class SinarStiFile : IImageFormatReader<SinarStiFile>, IImageToRawImage<SinarStiFile>,
  IImageInfoReader<SinarStiFile>, IMultiImageFileFormat<SinarStiFile> {

  internal const ushort TagOrientation = 274;
  internal const ushort TagSinarText1 = 50454;
  internal const ushort TagSinarText2 = 50455;
  internal const int PhotometricCfa = 32803;

  static string IImageFormatMetadata<SinarStiFile>.PrimaryExtension => ".sti";
  static string[] IImageFormatMetadata<SinarStiFile>.FileExtensions => [".sti"];
  static FormatCapability IImageFormatMetadata<SinarStiFile>.Capabilities => FormatCapability.MultiImage;
  static SinarStiFile IImageFormatReader<SinarStiFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);

  /// <summary>Each exposure's mosaic, as stored (LibRaw's <c>raw_image</c> with <c>shot_select</c> 1–4).</summary>
  public IReadOnlyList<CameraRawSensor> Shots { get; init; } = [];

  /// <summary>
  /// For a four-shot file, the merged picture as LibRaw builds it: four samples per pixel in LibRaw's
  /// order red, green, blue, second green; null for a one-shot file.
  /// </summary>
  public CameraRawSensor? Composite { get; init; }

  public string Make { get; init; } = "";

  public string Model { get; init; } = "";

  /// <summary>The CFA directory's TIFF orientation (1 upright, 3 turned 180°, 6/8 turned 90°).</summary>
  public int Orientation { get; init; } = 1;

  /// <summary>A Sinar TIFF with a CFA directory stored as one or four tiles.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => _Find(header.ToArray()) != null ? true : null;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (_Find(header.ToArray()) is not { } found)
      return null;

    var width = (int)found.Raw.UInt(DngDirectory.TagImageWidth);
    var height = (int)found.Raw.UInt(DngDirectory.TagImageLength);
    var orientation = (int)found.Raw.UInt(TagOrientation, 1);
    if (orientation is 5 or 6 or 7 or 8)
      (width, height) = (height, width);
    var shots = (int)found.Raw.Count(DngDirectory.TagTileOffsets);
    return new(width, height, 24, "RGB (Bayer)", shots == 4 ? "Sinar four-shot 16-bit" : "Sinar one-shot 16-bit", shots == 4 ? 5 : 1);
  }

  public static int ImageCount(SinarStiFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Shots.Count + (file.Composite != null ? 1 : 0);
  }

  public static RawImage ToRawImage(SinarStiFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(SinarStiFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if ((uint)index >= (uint)ImageCount(file))
      throw new ArgumentOutOfRangeException(nameof(index), index, $"The file has {ImageCount(file)} pages.");

    CameraRawSensor sensor;
    if (file.Composite is { } composite) {
      sensor = index == 0 ? _ThreeChannel(composite) : file.Shots[index - 1];
    } else
      sensor = file.Shots[index];

    var (width, height, rgb) = SensorRenderer.Render(sensor);
    return _Orient(width, height, rgb, file.Orientation);
  }

  public static SinarStiFile FromSpan(ReadOnlySpan<byte> data) {
    var bytes = data.ToArray();
    if (_Find(bytes) is not { } found)
      throw new InvalidDataException("Not a Sinar raw: no Sinar TIFF with a 16-bit CFA directory stored as one or four tiles.");

    var (make, model, raw, balance) = found;
    var width = (int)raw.UInt(DngDirectory.TagImageWidth);
    var height = (int)raw.UInt(DngDirectory.TagImageLength);
    var offsets = raw.UInts(DngDirectory.TagTileOffsets);
    var frameBytes = (long)width * height * 2;
    foreach (var offset in offsets)
      if (offset > bytes.Length || frameBytes > bytes.Length - offset)
        throw new InvalidDataException($"Sinar frame at byte {offset} ({width} x {height} x 16 bits) runs past the end of the file.");

    var pattern = raw.Bytes(DngDirectory.TagCfaPattern);
    if (pattern.Length != 4 || Array.Exists(pattern, static c => c > 2))
      pattern = [1, 0, 2, 1];

    var shots = new List<CameraRawSensor>();
    foreach (var offset in offsets) {
      var samples = new ushort[width * height];
      var source = bytes.AsSpan((int)offset, (int)frameBytes);
      for (var i = 0; i < samples.Length; ++i)
        samples[i] = raw.LittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(source[(i * 2)..]) : BinaryPrimitives.ReadUInt16BigEndian(source[(i * 2)..]);

      shots.Add(new() {
        Width = width,
        Height = height,
        Samples = samples,
        BitsPerSample = 14,
        CfaWidth = 2,
        CfaHeight = 2,
        CfaPattern = pattern,
        WhiteLevel = 0x3FFF,
        WhiteBalance = balance,
        Codec = offsets.Length == 4 ? "Sinar four-shot 16-bit" : "Sinar one-shot 16-bit",
      });
    }

    return new() {
      Make = make,
      Model = model,
      Orientation = (int)raw.UInt(TagOrientation, 1),
      Shots = shots,
      Composite = shots.Count == 4 ? _Merge(shots, balance) : null,
    };
  }

  /// <summary>
  /// LibRaw's <c>sinar_4shot_load_raw</c>: shot s is shifted by (s &amp; 1) columns and (s &gt;&gt; 1 &amp; 1) rows,
  /// and each sample lands in the colour slot <c>(row &amp; 1) * 3 ^ (~col &amp; 1)</c>.
  /// </summary>
  private static CameraRawSensor _Merge(List<CameraRawSensor> shots, float[]? balance) {
    var rawWidth = shots[0].Width;
    var rawHeight = shots[0].Height;
    var samples = new ushort[rawWidth * rawHeight * 4];
    for (var shot = 0; shot < 4; ++shot) {
      var pixels = shots[shot].Samples;
      for (var row = 0; row < rawHeight; ++row) {
        var r = row - (shot >> 1 & 1);
        if ((uint)r >= (uint)rawHeight)
          continue;
        for (var col = 0; col < rawWidth; ++col) {
          var c = col - (shot & 1);
          if ((uint)c >= (uint)rawWidth)
            continue;
          samples[(r * rawWidth + c) * 4 + ((row & 1) * 3 ^ (~col & 1))] = pixels[row * rawWidth + col];
        }
      }
    }

    return new() {
      Width = rawWidth,
      Height = rawHeight,
      Channels = 4,
      Samples = samples,
      BitsPerSample = 14,
      WhiteLevel = 0x3FFF,
      WhiteBalance = balance,
      Codec = "Sinar four-shot 16-bit",
    };
  }

  /// <summary>The composite with its two greens averaged, for rendering.</summary>
  private static CameraRawSensor _ThreeChannel(CameraRawSensor composite) {
    var pixels = composite.Width * composite.Height;
    var rgb = new ushort[pixels * 3];
    for (var i = 0; i < pixels; ++i) {
      rgb[i * 3] = composite.Samples[i * 4];
      rgb[i * 3 + 1] = (ushort)((composite.Samples[i * 4 + 1] + composite.Samples[i * 4 + 3] + 1) >> 1);
      rgb[i * 3 + 2] = composite.Samples[i * 4 + 2];
    }

    return new() {
      Width = composite.Width,
      Height = composite.Height,
      Channels = 3,
      Samples = rgb,
      BitsPerSample = composite.BitsPerSample,
      WhiteLevel = composite.WhiteLevel,
      WhiteBalance = composite.WhiteBalance,
      Codec = composite.Codec,
    };
  }

  /// <summary>Turns a developed picture as its TIFF orientation says (mirrored orientations are turned without the mirror).</summary>
  private static RawImage _Orient(int width, int height, byte[] rgb, int orientation) {
    if (orientation is not (3 or 6 or 8))
      return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };

    var turned = new byte[rgb.Length];
    var (outWidth, outHeight) = orientation == 3 ? (width, height) : (height, width);
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var (tx, ty) = orientation switch {
          3 => (width - 1 - x, height - 1 - y),
          6 => (height - 1 - y, x),
          _ => (y, width - 1 - x),
        };
        rgb.AsSpan((y * width + x) * 3, 3).CopyTo(turned.AsSpan((ty * outWidth + tx) * 3));
      }

    return new() { Width = outWidth, Height = outHeight, Format = PixelFormat.Rgb24, PixelData = turned };
  }

  /// <summary>Make, model, the CFA directory and the white balance, or null when this is not a Sinar raw.</summary>
  private static (string Make, string Model, DngDirectory Raw, float[]? Balance)? _Find(byte[] data) {
    List<DngDirectory> all;
    try {
      all = DngDirectory.ReadAll(data);
    } catch (InvalidDataException) {
      return null;
    }

    if (all.Count == 0 || all.Exists(static d => d.Has(DngDirectory.TagDngVersion)))
      return null;

    var make = all.Find(static d => d.Has(DngDirectory.TagMake))?.Ascii(DngDirectory.TagMake) ?? "";
    if (!make.StartsWith("Sinar", StringComparison.OrdinalIgnoreCase))
      return null;

    var model = all.Find(static d => d.Has(DngDirectory.TagModel))?.Ascii(DngDirectory.TagModel) ?? "";
    float[]? balance = null;
    foreach (var directory in all)
      foreach (var tag in new[] { TagSinarText1, TagSinarText2 })
        if (_Neutral(directory.Bytes(tag)) is { } neutral)
          balance = neutral;

    foreach (var directory in all) {
      if (directory.UInt(DngDirectory.TagPhotometric) != PhotometricCfa || directory.UInt(DngDirectory.TagCompression, 1) != 1
          || directory.UInt(DngDirectory.TagBitsPerSample) != 16 || directory.UInt(DngDirectory.TagSamplesPerPixel, 1) != 1)
        continue;

      var width = directory.UInt(DngDirectory.TagImageWidth);
      var height = directory.UInt(DngDirectory.TagImageLength);
      var tiles = directory.Count(DngDirectory.TagTileOffsets);
      if (width is 0 or > 65535 || height is 0 or > 65535 || tiles is not (1 or 4))
        continue;
      // One tile must cover the frame; four tiles are four frames.
      if (directory.UInt(DngDirectory.TagTileWidth, width) < width || directory.UInt(DngDirectory.TagTileLength, height) < height)
        continue;

      return (make, model, directory, balance);
    }

    return null;
  }

  /// <summary>The multipliers on the <c>Neutral r g b</c> line of a Sinar text tag, as LibRaw reads them.</summary>
  private static float[]? _Neutral(byte[] text) {
    if (text.Length == 0)
      return null;

    foreach (var line in Encoding.ASCII.GetString(text).Split('\n', '\r')) {
      if (!line.StartsWith("Neutral ", StringComparison.Ordinal))
        continue;

      var parts = line[8..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
      if (parts.Length >= 3
          && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var r)
          && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var g)
          && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && g > 0)
        return [r / g, 1f, b / g];
    }

    return null;
  }
}

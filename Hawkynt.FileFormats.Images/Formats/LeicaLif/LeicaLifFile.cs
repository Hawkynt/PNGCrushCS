using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using FileFormat.Core;

namespace FileFormat.LeicaLif;

/// <summary>
/// A Leica LAS X image file: LIF (a tree of elements and their memory blocks), LOF (one image), or a project of many
/// files: XLEF, XLCF and XLLF (folders) and XLIF (the description of an image whose samples are in files beside it).
/// </summary>
/// <remarks>
/// <para>
/// Every image element is a stack of planes, one per combination of the axes other than X and Y
/// (Z, T, wavelength, mosaic tile, ...), the first listed axis varying fastest; a line scan without Y
/// takes its rows from the first axis after X. A plane is one page
/// per channel, and three channels in a row that are red, green and blue make one colour
/// page. Samples are addressed through the channels' and dimensions' byte increments, so planar,
/// interleaved and padded layouts all read alike.
/// </para>
/// <para>
/// 8-bit samples come out as Gray8, 9 to 16-bit ones as Gray16 with the stored value kept (a 12-bit
/// camera's 4095 stays 4095), wider integers and floats of 16, 32 and 64 bits as GrayF32 with their values kept; RGB
/// triples as Rgb24 or Rgb48.
/// </para>
/// </remarks>
[FormatMimeType("image/x-leica-lif")]
[VerifiedBy(ConformanceOracle.LifFile)]
public sealed class LeicaLifFile :
  IImageFormatReader<LeicaLifFile>, IImageToRawImage<LeicaLifFile>,
  IImageFromRawImage<LeicaLifFile>, IImageFormatWriter<LeicaLifFile>,
  IImageInfoReader<LeicaLifFile>, IMultiImageFileFormat<LeicaLifFile> {

  /// <summary>What precedes the names under which a picture carries what it cannot show.</summary>
  private const string _KEYWORD_PREFIX = "Leica.";

  static string IImageFormatMetadata<LeicaLifFile>.PrimaryExtension => ".lif";
  static string[] IImageFormatMetadata<LeicaLifFile>.FileExtensions => [".lif", ".lof", ".xlef", ".xlif", ".xlcf"];
  static FormatCapability IImageFormatMetadata<LeicaLifFile>.Capabilities => FormatCapability.MultiImage;

  static bool? IImageFormatMetadata<LeicaLifFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => LeicaLifReader.HasSignature(header) || LeicaLifProject.IsStart(header) ? true : null;

  static LeicaLifFile IImageFormatReader<LeicaLifFile>.FromSpan(ReadOnlySpan<byte> data) => LeicaLifReader.FromSpan(data);
  static LeicaLifFile IImageFormatReader<LeicaLifFile>.FromFile(FileInfo file) => LeicaLifReader.FromFile(file);
  static byte[] IImageFormatWriter<LeicaLifFile>.ToBytes(LeicaLifFile file) => LeicaLifWriter.ToBytes(file);
  static void IImageFormatWriter<LeicaLifFile>.WriteCompanions(LeicaLifFile file, FileInfo target) => LeicaLifWriter.WriteCompanions(file, target);

  /// <summary>The header's <c>Version</c>: 1 (32-bit memory block sizes) or 2 (64-bit).</summary>
  public int Version { get; init; } = 2;

  /// <summary>Which of Leica's files this is.</summary>
  public LeicaLifKind Kind { get; init; }

  /// <summary>Whether the file is a LOF, which holds one image, rather than a LIF.</summary>
  public bool IsObjectFile => this.Kind == LeicaLifKind.ObjectFile;

  /// <summary>
  /// The XML header as read. A file that has one is written with it and with its <see cref="Blocks"/> or
  /// <see cref="Files"/>; for one without, the header is made from the <see cref="Images"/>.
  /// </summary>
  public string Header { get; init; } = string.Empty;

  /// <summary>The bytes the XML of a project was read from, whatever its encoding.</summary>
  internal byte[]? Source { get; init; }

  /// <summary>The image elements in document order. Those without any data, from recordings that were stopped, are left out.</summary>
  public IReadOnlyList<LeicaLifImage> Images { get; init; } = [];

  /// <summary>All memory blocks of a LIF in the order of the file, those of no image too.</summary>
  public IReadOnlyList<LeicaLifMemoryBlock> Blocks { get; init; } = [];

  /// <summary>The other files of a project, by their paths from the file that was opened, with <c>/</c> between folders.</summary>
  public IReadOnlyDictionary<string, byte[]> Files { get; init; } = new Dictionary<string, byte[]>();

  /// <summary>Files a project names that are not there. Their images are left out.</summary>
  public IReadOnlyList<string> MissingFiles { get; init; } = [];

  public int Width => this.Images.Count > 0 ? this.Images[0].Width : 0;
  public int Height => this.Images.Count > 0 ? this.Images[0].Height : 0;

  /// <summary>Reads header-level facts; the XML header comes first, but its memory blocks are checked too, so this needs the whole file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = LeicaLifReader.FromSpan(header);
      var first = file.Images[0];
      var bits = 0;
      foreach (var channel in first.Channels)
        bits += channel.SampleSize * 8;
      return new(first.Width, first.Height, bits, first.IsRgb ? "RGB" : $"{first.Channels.Count} channel(s)", "none", ImageCount(file));
    } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static int ImageCount(LeicaLifFile file) {
    ArgumentNullException.ThrowIfNull(file);
    long count = 0;
    foreach (var image in file.Images)
      count += image.Pages;
    return (int)Math.Min(count, int.MaxValue);
  }

  public static RawImage ToRawImage(LeicaLifFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(LeicaLifFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    long remaining = index;
    foreach (var image in file.Images) {
      if (remaining >= 0 && remaining < image.Pages)
        return ToRawImage(image, remaining);

      remaining -= image.Pages;
    }

    throw new ArgumentOutOfRangeException(nameof(index), index, $"Leica LIF file has {ImageCount(file)} pages.");
  }

  /// <summary>Converts one page of one image: the channels of the first plane come first.</summary>
  public static RawImage ToRawImage(LeicaLifImage image, long page) {
    ArgumentNullException.ThrowIfNull(image);
    if (page < 0 || page >= image.Pages)
      throw new ArgumentOutOfRangeException(nameof(page), page, $"Leica LIF image has {image.Pages} pages.");

    var groups = image.ChannelGroups;
    return _ToRawImage(image, page / groups.Count, groups[(int)(page % groups.Count)]);
  }

  /// <summary>Converts one plane of one image; <paramref name="channel"/> picks a channel, or -1 for the first RGB triple.</summary>
  public static RawImage ToRawImage(LeicaLifImage image, long plane, int channel) {
    ArgumentNullException.ThrowIfNull(image);
    if (plane < 0 || plane >= image.Planes)
      throw new ArgumentOutOfRangeException(nameof(plane), plane, $"Leica LIF image has {image.Planes} planes.");
    if (channel < -1 || channel >= image.Channels.Count || channel == -1 && !image.IsRgb)
      throw new ArgumentOutOfRangeException(nameof(channel), channel, "Leica LIF channel out of range.");

    return _ToRawImage(image, plane, channel < 0 ? image.ChannelGroups[0] : [image.Channels[channel]]);
  }

  private static RawImage _ToRawImage(LeicaLifImage image, long plane, LeicaLifChannel[] channels) {
    var origin = image.OffsetOf(plane);
    var width = image.Width;
    var height = image.Height;
    var xStep = image.Dimension(1)?.BytesInc ?? 0;
    var yStep = image.RowDimension?.BytesInc ?? 0;
    var size = channels[0].SampleSize;
    var isFraction = channels[0].DataType != 0 || size > 2;
    if (isFraction && channels.Length > 1)
      throw new NotSupportedException("Leica LIF RGB images wider than 16 bits per sample are not supported.");

    var step = isFraction ? 4 : size;
    var output = new byte[checked(width * height * channels.Length * step)];
    var at = 0;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        foreach (var channel in channels) {
          var sample = image.Memory.AsSpan((int)(origin + channel.BytesInc + y * yStep + x * xStep), size);
          var target = output.AsSpan(at);
          if (isFraction)
            BinaryPrimitives.WriteSingleLittleEndian(target, (channel.DataType, size) switch {
              (1, 2) => (float)BinaryPrimitives.ReadHalfLittleEndian(sample),
              (1, 4) => BinaryPrimitives.ReadSingleLittleEndian(sample),
              (1, _) => (float)BinaryPrimitives.ReadDoubleLittleEndian(sample),
              (_, 4) => BinaryPrimitives.ReadUInt32LittleEndian(sample),
              _ => BinaryPrimitives.ReadUInt64LittleEndian(sample),
            });
          else if (size == 1)
            target[0] = sample[0];
          else
            BinaryPrimitives.WriteUInt16BigEndian(target, BinaryPrimitives.ReadUInt16LittleEndian(sample));

          at += step;
        }

    return new() {
      Width = width,
      Height = height,
      Format = (channels.Length, isFraction, size) switch {
        (1, true, _) => PixelFormat.GrayF32,
        (1, _, 1) => PixelFormat.Gray8,
        (1, _, _) => PixelFormat.Gray16,
        (_, _, 1) => PixelFormat.Rgb24,
        _ => PixelFormat.Rgb48,
      },
      PixelData = output,
      Metadata = new() { TextEntries = _TextEntries(image, plane, channels) },
    };
  }

  private static readonly Dictionary<int, string> _axisNames = new() {
    [1] = "X", [2] = "Y", [3] = "Z", [4] = "T", [5] = "Emission", [6] = "Rotation", [7] = "XTSlice", [8] = "TSlice", [9] = "Excitation", [10] = "Tile", [11] = "Loop",
  };

  private static string _Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

  /// <summary>What a picture cannot show, as text with keywords that a writer of any format can keep.</summary>
  private static List<TextMetadataEntry> _TextEntries(LeicaLifImage image, long plane, LeicaLifChannel[] channels) {
    var entries = new List<TextMetadataEntry>();
    void Add(string key, string text) {
      if (text.Length > 0)
        entries.Add(new(_KEYWORD_PREFIX + key, text));
    }

    Add("Name", image.Name);
    if (channels is [var channel]) {
      Add("Resolution", channel.Resolution.ToString(CultureInfo.InvariantCulture));
      Add("LUT", channel.LutName);
      Add("Dye", channel.DyeName);
    }

    // Columns and rows have an origin and a length, every other axis the place of this plane.
    var rows = image.RowDimension;
    foreach (var dimension in image.Dimensions) {
      var name = _axisNames.GetValueOrDefault(dimension.DimId) ?? "Axis" + dimension.DimId.ToString(CultureInfo.InvariantCulture);
      if (dimension.DimId == 1 || ReferenceEquals(dimension, rows)) {
        Add(name, $"{_Number(dimension.Origin)} {_Number(dimension.Length)} {dimension.Unit}".TrimEnd());
        continue;
      }

      var index = (int)(plane % dimension.Count);
      plane /= dimension.Count;
      Add(name, dimension.DimId == 10 && index < image.Tiles.Count
        ? $"{index} {_Number(image.Tiles[index].X)} {_Number(image.Tiles[index].Y)} m"
        : $"{index} {_Number(dimension.PositionOf(index))} {dimension.Unit}".TrimEnd());
    }

    if (image.TimeStamps.Count > 0)
      Add("Started", image.TimeStamps[0].ToString("O", CultureInfo.InvariantCulture));

    return entries;
  }

  /// <summary>Makes a LIF with one image element.</summary>
  /// <remarks>
  /// Gray8, Gray16 and GrayF32 become one channel, Rgb24 and Rgb48 a red, green and blue channel
  /// stored interleaved; every other format is converted to the nearest of these (alpha is not stored).
  /// A picture that came from a Leica file gets its name, size, colour table and bits per sample back.
  /// </remarks>
  public static LeicaLifFile FromRawImage(RawImage image) => new() { Images = [_ImageOf(image)] };

  /// <summary>Makes the kind of file that has this extension; the files of a project are called <c>Image</c>.</summary>
  static LeicaLifFile IImageFromRawImage<LeicaLifFile>.FromRawImage(RawImage image, string extension) => _FromRawImage(image, "Image" + extension);

  /// <summary>Makes the kind of file that has this extension; the files of a project are called like the target.</summary>
  static LeicaLifFile IImageFromRawImage<LeicaLifFile>.FromRawImage(RawImage image, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    return _FromRawImage(image, target.Name);
  }

  private static LeicaLifFile _FromRawImage(RawImage image, string name) => Path.GetExtension(name).ToLowerInvariant() switch {
    ".lof" => new() { Kind = LeicaLifKind.ObjectFile, Images = [_ImageOf(image)] },
    ".xlef" or ".xlcf" or ".xlif" => LeicaLifWriter.ToProject([_ImageOf(image)], name),
    _ => FromRawImage(image),
  };

  private static LeicaLifImage _ImageOf(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A Leica file needs a picture of at least one pixel.", nameof(image));

    var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword.StartsWith(_KEYWORD_PREFIX, StringComparison.OrdinalIgnoreCase))
        entries[entry.Keyword[_KEYWORD_PREFIX.Length..]] = entry.Text;

    var format = image.Format switch {
      PixelFormat.Gray8 => PixelFormat.Gray8,
      PixelFormat.Gray16 or PixelFormat.Gray10 or PixelFormat.GrayAlpha32 => PixelFormat.Gray16,
      PixelFormat.GrayF32 or PixelFormat.GrayF16 or PixelFormat.GrayAlphaF32 or PixelFormat.GrayAlphaF16 => PixelFormat.GrayF32,
      PixelFormat.Rgb48 or PixelFormat.Rgba64 => PixelFormat.Rgb48,
      _ => PixelFormat.Rgb24,
    };
    var source = image.EnsureFormat(format);
    var pixels = checked(image.Width * image.Height);

    var (resolution, type, size, count) = format switch {
      PixelFormat.Gray8 => (8, 0, 1, 1),
      PixelFormat.Gray16 => (16, 0, 2, 1),
      PixelFormat.GrayF32 => (32, 1, 4, 1),
      PixelFormat.Rgb48 => (16, 0, 2, 3),
      _ => (8, 0, 1, 3),
    };

    var memory = source.PixelData.AsSpan(0, pixels * size * count).ToArray();
    if (size == 2)
      for (var i = 0; i < memory.Length; i += 2)
        (memory[i], memory[i + 1]) = (memory[i + 1], memory[i]);

    // Colour is stored blue, green, red with the channels listed in that order (tags 3, 2, 1), the
    // order of LAS X's RGB images that liffile undoes and Bio-Formats assumes.
    if (count == 3)
      for (var i = 0; i < memory.Length; i += 3 * size)
        for (var b = 0; b < size; ++b)
          (memory[i + b], memory[i + 2 * size + b]) = (memory[i + 2 * size + b], memory[i + b]);

    // Samples of 9 to 15 bits say so, as long as all of them fit.
    if (format == PixelFormat.Gray16 && int.TryParse(entries.GetValueOrDefault("Resolution"), NumberStyles.None, CultureInfo.InvariantCulture, out var bits) && bits is > 8 and < 16) {
      var fits = true;
      for (var i = 0; fits && i < memory.Length; i += 2)
        fits = BinaryPrimitives.ReadUInt16LittleEndian(memory.AsSpan(i)) >> bits == 0;
      if (fits)
        resolution = bits;
    }

    var channels = new List<LeicaLifChannel>();
    if (count == 1)
      channels.Add(new(type, resolution, 0, 0, _Plain(entries, "LUT") ?? "Gray") { DyeName = _Plain(entries, "Dye") ?? string.Empty });
    else
      for (var c = 0; c < count; ++c)
        channels.Add(new(type, resolution, c * size, 3 - c, c switch { 0 => "Blue", 1 => "Green", _ => "Red" }));

    var pixel = (long)size * count;
    var (x, y) = (_Axis(entries, "X"), _Axis(entries, "Y"));
    var name = _Plain(entries, "Name") ?? "Image";
    return new() {
      Name = name,
      Path = name,
      Channels = channels,
      Dimensions = [
        new(1, image.Width, pixel, x.Origin, x.Length, x.Unit),
        new(2, image.Height, pixel * image.Width, y.Origin, y.Length, y.Unit),
      ],
      MemoryBlockId = "MemBlock_1",
      Memory = memory,
    };
  }

  /// <summary>A text that can stand in XML, or <c>null</c>.</summary>
  private static string? _Plain(Dictionary<string, string> entries, string key) {
    if (entries.GetValueOrDefault(key) is not { Length: > 0 } text)
      return null;

    try {
      return XmlConvert.VerifyXmlChars(text);
    } catch (XmlException) {
      return null;
    }
  }

  private static (double Origin, double Length, string Unit) _Axis(Dictionary<string, string> entries, string key) {
    var parts = _Plain(entries, key)?.Split(' ', 3);
    return parts is [var from, var over, ..]
      && double.TryParse(from, NumberStyles.Float, CultureInfo.InvariantCulture, out var origin) && double.IsFinite(origin)
      && double.TryParse(over, NumberStyles.Float, CultureInfo.InvariantCulture, out var length) && double.IsFinite(length)
        ? (origin, length, parts.Length > 2 ? parts[2] : string.Empty) : (0, 0, "m");
  }
}

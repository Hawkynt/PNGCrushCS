using System;
using System.IO;
using System.Text;
using FileFormat.ArcInfoAsciiGrid;
using FileFormat.Core;

namespace FileFormat.SurferGrid;

/// <summary>A text grid of Golden Software's Surfer (.grd, <c>DSAA</c>).</summary>
/// <remarks>Built from Golden Software's description and GDAL's <c>gsagdataset.cpp</c> (MIT); see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
[FormatMagicBytes([0x44, 0x53, 0x41, 0x41])]
public sealed class SurferAsciiGridFile : SurferGrid,
    IImageFormatReader<SurferAsciiGridFile>, IImageToRawImage<SurferAsciiGridFile>,
    IImageFromRawImage<SurferAsciiGridFile>, IImageFormatWriter<SurferAsciiGridFile>,
    IImageInfoReader<SurferAsciiGridFile> {

  static string IImageFormatMetadata<SurferAsciiGridFile>.PrimaryExtension => ".grd";
  static string[] IImageFormatMetadata<SurferAsciiGridFile>.FileExtensions => [".grd"];
  static SurferAsciiGridFile IImageFormatReader<SurferAsciiGridFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<SurferAsciiGridFile>.ToBytes(SurferAsciiGridFile file) => ToBytes(file);

  /// <summary>Whether the text opens with <c>DSAA</c> as a word of its own.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => !header.StartsWith("DSAA"u8) ? false : header.Length == 4 ? null : header[4] <= ' ';

  /// <summary>X of the last column of nodes.</summary>
  public double MaximumX { get; init; }

  /// <summary>Y of the highest row of nodes.</summary>
  public double MaximumY { get; init; }

  /// <inheritdoc/>
  public override SurferGridBounds Bounds => new(this.MinimumX, this.MaximumX, this.MinimumY, this.MaximumY);

  /// <summary>Reads a grid from bytes.</summary>
  public static SurferAsciiGridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static SurferAsciiGridFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      return SurferGridPicture.Describe(_Read(header, true));
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static SurferAsciiGridFile _Read(ReadOnlySpan<byte> data, bool allowPartial) {
    if (MatchesSignature(data) != true)
      throw new InvalidDataException("Not a Surfer text grid: it does not open with DSAA.");

    var position = 4;
    var width = _Count(data, ref position, "columns");
    var height = _Count(data, ref position, "rows");
    var left = _Number(data, ref position, "smallest X");
    var right = _Number(data, ref position, "largest X");
    var bottom = _Number(data, ref position, "smallest Y");
    var top = _Number(data, ref position, "largest Y");
    var low = _Number(data, ref position, "smallest value");
    var high = _Number(data, ref position, "largest value");

    // Every value but the last takes a character and a separator, which bounds what the header can claim.
    var count = (long)width * height;
    var possible = (data.Length - position + 1L) / 2;
    if (count > possible && !allowPartial)
      throw new InvalidDataException($"The header states {width}x{height} nodes, more than the {data.Length - position} bytes after it can hold.");

    var values = new double[(int)Math.Min(count, possible)];
    for (var i = 0; i < values.Length; ++i) {
      var token = ArcInfoAsciiGridHeader.NextToken(data, ref position);
      if (token.Length == 0 || allowPartial && position == data.Length && count > i + 1) {
        if (!allowPartial)
          throw new InvalidDataException($"The grid ends after {i} of {count} values.");

        Array.Resize(ref values, i);
        break;
      }

      if (!ArcInfoAsciiGridHeader.TryNumber(token, out values[i], out _))
        throw new InvalidDataException($"Value {i % width} of row {i / width} is not a number.");
    }

    if (values.Length < count)
      values = [.. values, low, high];
    else {
      if (!allowPartial && ArcInfoAsciiGridHeader.NextToken(data, ref position).Length != 0)
        throw new InvalidDataException($"More values follow the {width}x{height} nodes the header states.");

      SurferGridPicture.FlipRows(values, width);
    }

    return new() {
      Width = width, Height = height,
      MinimumX = left, MaximumX = right, MinimumY = bottom, MaximumY = top, MinimumZ = low, MaximumZ = high,
      Values = values,
    };
  }

  private static int _Count(ReadOnlySpan<byte> data, ref int position, string what)
    => _Number(data, ref position, "number of " + what) is >= 1 and <= int.MaxValue and var count && count == Math.Floor(count)
      ? (int)count
      : throw new InvalidDataException($"The header's number of {what} is no count.");

  private static double _Number(ReadOnlySpan<byte> data, ref int position, string what)
    => ArcInfoAsciiGridHeader.TryNumber(ArcInfoAsciiGridHeader.NextToken(data, ref position), out var value, out _) && double.IsFinite(value)
      ? value
      : throw new InvalidDataException($"The header's {what} is missing or no finite number.");

  /// <summary>Writes a grid as Surfer and GDAL lay it out. Every number reads back as itself.</summary>
  public static byte[] ToBytes(SurferAsciiGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    file.CheckWritable();
    var (low, high) = file.ValueRange();
    var text = new StringBuilder(file.Values.Length * 4 + 128);
    text.Append("DSAA\r\n").Append(file.Width).Append(' ').Append(file.Height).Append("\r\n");
    foreach (var (first, second) in new[] { (file.MinimumX, file.MaximumX), (file.MinimumY, file.MaximumY), (low, high) })
      text.Append(ArcInfoAsciiGridHeader.Text(first)).Append(' ').Append(ArcInfoAsciiGridHeader.Text(second)).Append("\r\n");

    for (var y = file.Height - 1; y >= 0; --y) {
      for (var x = 0; x < file.Width; ++x) {
        var value = file.Values[y * file.Width + x];
        if (double.IsNegativeInfinity(value))
          throw new ArgumentException("A Surfer text grid has no form for an infinite value.", nameof(file));

        text.Append(ArcInfoAsciiGridHeader.Text(double.IsFinite(value) ? value : DefaultBlankValue)).Append(' ');
        if (x % 10 == 9 || x == file.Width - 1)
          text.Append("\r\n");
      }

      text.Append("\r\n");
    }

    return Encoding.ASCII.GetBytes(text.ToString());
  }

  /// <summary>Draws the grid in grey, with nodes that hold no data transparent.</summary>
  public static RawImage ToRawImage(SurferAsciiGridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return SurferGridPicture.Draw(file);
  }

  /// <summary>Makes a grid of whole numbers from a picture's grey samples.</summary>
  public static SurferAsciiGridFile FromRawImage(RawImage image) {
    var samples = SurferGridPicture.Take(image);
    return new() {
      Width = image.Width, Height = image.Height,
      MinimumX = samples.Bounds.MinimumX, MaximumX = samples.Bounds.MaximumX,
      MinimumY = samples.Bounds.MinimumY, MaximumY = samples.Bounds.MaximumY,
      MaximumZ = samples.MaximumZ, Values = samples.Values,
    };
  }
}

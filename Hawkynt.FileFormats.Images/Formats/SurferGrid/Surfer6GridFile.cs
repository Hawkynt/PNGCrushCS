using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.SurferGrid;

/// <summary>A binary grid of Golden Software's Surfer 6 (.grd, <c>DSBB</c>): single-precision values.</summary>
/// <remarks>Built from Golden Software's description and GDAL's <c>gsbgdataset.cpp</c> (MIT); see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
[FormatMagicBytes([0x44, 0x53, 0x42, 0x42])]
public sealed class Surfer6GridFile : SurferGrid,
    IImageFormatReader<Surfer6GridFile>, IImageToRawImage<Surfer6GridFile>,
    IImageFromRawImage<Surfer6GridFile>, IImageFormatWriter<Surfer6GridFile>,
    IImageInfoReader<Surfer6GridFile> {

  private const int _HEADER_SIZE = 56;

  static string IImageFormatMetadata<Surfer6GridFile>.PrimaryExtension => ".grd";
  static string[] IImageFormatMetadata<Surfer6GridFile>.FileExtensions => [".grd"];
  static Surfer6GridFile IImageFormatReader<Surfer6GridFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<Surfer6GridFile>.ToBytes(Surfer6GridFile file) => ToBytes(file);

  /// <summary>X of the last column of nodes.</summary>
  public double MaximumX { get; init; }

  /// <summary>Y of the highest row of nodes.</summary>
  public double MaximumY { get; init; }

  /// <inheritdoc/>
  public override SurferGridBounds Bounds => new(this.MinimumX, this.MaximumX, this.MinimumY, this.MaximumY);

  /// <summary>Reads a grid from bytes.</summary>
  public static Surfer6GridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static Surfer6GridFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      return SurferGridPicture.Describe(_Read(header, true));
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static Surfer6GridFile _Read(ReadOnlySpan<byte> data, bool allowPartial) {
    if (!data.StartsWith("DSBB"u8))
      throw new InvalidDataException("Not a Surfer 6 grid: it does not open with DSBB.");
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException("The Surfer 6 grid ends within its header.");

    int width = BinaryPrimitives.ReadInt16LittleEndian(data[4..]);
    int height = BinaryPrimitives.ReadInt16LittleEndian(data[6..]);
    if (width < 1 || height < 1)
      throw new InvalidDataException($"The header states {width}x{height} nodes.");

    var cells = data[_HEADER_SIZE..];
    var count = width * height;
    var isWhole = cells.Length / sizeof(float) >= count;
    if (!isWhole && !allowPartial)
      throw new InvalidDataException($"The header states {width}x{height} nodes, more than the {cells.Length} bytes after it hold.");

    var low = BinaryPrimitives.ReadDoubleLittleEndian(data[40..]);
    var high = BinaryPrimitives.ReadDoubleLittleEndian(data[48..]);
    var values = new double[isWhole ? count : cells.Length / sizeof(float)];
    for (var i = 0; i < values.Length; ++i)
      values[i] = BinaryPrimitives.ReadSingleLittleEndian(cells[(i * sizeof(float))..]);

    if (isWhole)
      SurferGridPicture.FlipRows(values, width);
    else
      values = [.. values, low, high];

    return new() {
      Width = width, Height = height,
      MinimumX = BinaryPrimitives.ReadDoubleLittleEndian(data[8..]), MaximumX = BinaryPrimitives.ReadDoubleLittleEndian(data[16..]),
      MinimumY = BinaryPrimitives.ReadDoubleLittleEndian(data[24..]), MaximumY = BinaryPrimitives.ReadDoubleLittleEndian(data[32..]),
      MinimumZ = low, MaximumZ = high, Values = values,
    };
  }

  /// <summary>Writes a grid. Values are rounded to single precision, which is all the file holds.</summary>
  public static byte[] ToBytes(Surfer6GridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    file.CheckWritable();
    if (file.Width > short.MaxValue || file.Height > short.MaxValue)
      throw new ArgumentException($"A Surfer 6 grid has at most {short.MaxValue} columns and rows, not {file.Width}x{file.Height}.", nameof(file));

    var data = new byte[checked(_HEADER_SIZE + file.Values.Length * sizeof(float))];
    "DSBB"u8.CopyTo(data);
    BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(4), (short)file.Width);
    BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(6), (short)file.Height);
    var (low, high) = file.ValueRange();
    var at = 8;
    foreach (var number in new[] { file.MinimumX, file.MaximumX, file.MinimumY, file.MaximumY, low, high }) {
      BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(at), number);
      at += sizeof(double);
    }

    for (var y = file.Height - 1; y >= 0; --y)
      foreach (var value in file.Values.AsSpan(y * file.Width, file.Width)) {
        var single = double.IsNaN(value) || value > float.MaxValue ? (float)DefaultBlankValue : (float)value;
        if (!float.IsFinite(single))
          throw new ArgumentException($"{value} does not fit a Surfer 6 grid.", nameof(file));

        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at), single);
        at += sizeof(float);
      }

    return data;
  }

  /// <summary>Draws the grid in grey, with nodes that hold no data transparent.</summary>
  public static RawImage ToRawImage(Surfer6GridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return SurferGridPicture.Draw(file);
  }

  /// <summary>Makes a grid of whole numbers from a picture's grey samples.</summary>
  public static Surfer6GridFile FromRawImage(RawImage image) {
    var samples = SurferGridPicture.Take(image);
    return new() {
      Width = image.Width, Height = image.Height,
      MinimumX = samples.Bounds.MinimumX, MaximumX = samples.Bounds.MaximumX,
      MinimumY = samples.Bounds.MinimumY, MaximumY = samples.Bounds.MaximumY,
      MaximumZ = samples.MaximumZ, Values = samples.Values,
    };
  }
}

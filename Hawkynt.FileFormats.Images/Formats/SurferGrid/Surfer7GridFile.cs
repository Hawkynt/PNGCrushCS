using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.SurferGrid;

/// <summary>A binary grid of Golden Software's Surfer 7 and later (.grd, <c>DSRB</c>): double-precision values in tagged sections.</summary>
/// <remarks>Built from Golden Software's description and GDAL's <c>gs7bgdataset.cpp</c> (MIT); see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
[FormatMagicBytes([0x44, 0x53, 0x52, 0x42])]
public sealed class Surfer7GridFile : SurferGrid,
    IImageFormatReader<Surfer7GridFile>, IImageToRawImage<Surfer7GridFile>,
    IImageFromRawImage<Surfer7GridFile>, IImageFormatWriter<Surfer7GridFile>,
    IImageInfoReader<Surfer7GridFile> {

  private const int _TAG_SIZE = 8;
  private const int _GRID_SIZE = 72;

  static string IImageFormatMetadata<Surfer7GridFile>.PrimaryExtension => ".grd";
  static string[] IImageFormatMetadata<Surfer7GridFile>.FileExtensions => [".grd"];
  static Surfer7GridFile IImageFormatReader<Surfer7GridFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<Surfer7GridFile>.ToBytes(Surfer7GridFile file) => ToBytes(file);

  /// <summary>1 where every value from <see cref="BlankValue"/> up is no data, 2 where only that value is.</summary>
  public int Version { get; init; } = 1;

  /// <summary>The distance between two columns of nodes.</summary>
  public double ColumnSpacing { get; init; } = 1;

  /// <summary>The distance between two rows of nodes.</summary>
  public double RowSpacing { get; init; } = 1;

  /// <summary>The rotation the file states. Surfer does not use it, and neither does <see cref="ToRawImage"/>.</summary>
  public double Rotation { get; init; }

  /// <summary>The value of a node without data.</summary>
  public double BlankValue { get; init; } = DefaultBlankValue;

  /// <summary>Sections between the header and the grid.</summary>
  public IReadOnlyList<Surfer7Section> LeadingSections { get; init; } = [];

  /// <summary>Sections behind the grid's values; <see cref="Surfer7Fault.ReadFrom"/> finds the fault lines in them.</summary>
  public IReadOnlyList<Surfer7Section> TrailingSections { get; init; } = [];

  /// <inheritdoc/>
  public override SurferGridBounds Bounds => new(
    this.MinimumX, this.MinimumX + this.ColumnSpacing * (this.Width - 1),
    this.MinimumY, this.MinimumY + this.RowSpacing * (this.Height - 1)
  );

  /// <inheritdoc/>
  public override bool IsNoData(double value)
    => double.IsNaN(value) || (this.Version == 1 ? value >= this.BlankValue : value == this.BlankValue);

  internal override IEnumerable<(string Name, double Value)> Placement
    => base.Placement.Concat([("XSize", this.ColumnSpacing), ("YSize", this.RowSpacing), ("Rotation", this.Rotation)]);

  /// <summary>Reads a grid from bytes.</summary>
  public static Surfer7GridFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a grid from bytes.</summary>
  public static Surfer7GridFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      return SurferGridPicture.Describe(_Read(header, true));
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Takes the next section off the data.</summary>
  /// <param name="data">What is left of the file.</param>
  /// <param name="tag">The section's tag.</param>
  /// <param name="size">The size it states, which is more than what is returned where the data ends within it.</param>
  private static ReadOnlySpan<byte> _Next(ref ReadOnlySpan<byte> data, out uint tag, out uint size) {
    if (data.Length < _TAG_SIZE)
      throw new InvalidDataException("The Surfer 7 grid ends where a section should follow.");

    tag = BinaryPrimitives.ReadUInt32LittleEndian(data);
    size = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    data = data[_TAG_SIZE..];
    var section = data[..(int)Math.Min(size, (uint)data.Length)];
    data = data[section.Length..];
    return section;
  }

  private static ReadOnlySpan<byte> _NextWhole(ref ReadOnlySpan<byte> data, out uint tag) {
    var section = _Next(ref data, out tag, out var size);
    return section.Length == size
      ? section
      : throw new InvalidDataException($"A section states {size} bytes, of which {section.Length} are there.");
  }

  private static Surfer7GridFile _Read(ReadOnlySpan<byte> data, bool allowPartial) {
    var header = data.StartsWith("DSRB"u8)
      ? _NextWhole(ref data, out _)
      : throw new InvalidDataException("Not a Surfer 7 grid: it does not open with DSRB.");
    var version = header.Length >= sizeof(int) ? BinaryPrimitives.ReadInt32LittleEndian(header) : 0;
    if (version is not (1 or 2))
      throw new InvalidDataException($"Surfer 7 grids have version 1 or 2, not {version}.");

    var leading = new List<Surfer7Section>();
    var grid = _NextWhole(ref data, out var tag);
    for (; tag != Surfer7Section.GridTag; grid = _NextWhole(ref data, out tag))
      leading.Add(new(tag, grid.ToArray()));

    if (grid.Length < _GRID_SIZE)
      throw new InvalidDataException($"The grid section has {grid.Length} bytes in place of {_GRID_SIZE}.");

    var height = BinaryPrimitives.ReadInt32LittleEndian(grid);
    var width = BinaryPrimitives.ReadInt32LittleEndian(grid[4..]);
    if (width < 1 || height < 1)
      throw new InvalidDataException($"The header states {width}x{height} nodes.");

    var numbers = new double[8];
    for (var i = 0; i < numbers.Length; ++i)
      numbers[i] = BinaryPrimitives.ReadDoubleLittleEndian(grid[(8 + i * sizeof(double))..]);

    double[] values;
    var trailing = new List<Surfer7Section>();
    var count = (long)width * height;
    if (allowPartial && data.Length < _TAG_SIZE)
      values = numbers[4..6];
    else {
      var cells = _Next(ref data, out tag, out var size);
      if (tag != Surfer7Section.DataTag)
        throw new InvalidDataException("No data section follows the grid section.");
      if (size / sizeof(double) < count)
        throw new InvalidDataException($"The header states {width}x{height} nodes, more than the {size} bytes of the data section hold.");
      if (cells.Length != size && !allowPartial)
        throw new InvalidDataException($"The data section states {size} bytes, of which {cells.Length} are there.");

      values = new double[(int)Math.Min(count, cells.Length / sizeof(double))];
      for (var i = 0; i < values.Length; ++i)
        values[i] = BinaryPrimitives.ReadDoubleLittleEndian(cells[(i * sizeof(double))..]);

      if (values.Length == count)
        SurferGridPicture.FlipRows(values, width);
      else
        values = [.. values, .. numbers[4..6]];

      while (!allowPartial && data.Length > 0) {
        var section = _NextWhole(ref data, out tag);
        trailing.Add(new(tag, section.ToArray()));
      }
    }

    return new() {
      Version = version, Width = width, Height = height,
      MinimumX = numbers[0], MinimumY = numbers[1], ColumnSpacing = numbers[2], RowSpacing = numbers[3],
      MinimumZ = numbers[4], MaximumZ = numbers[5], Rotation = numbers[6], BlankValue = numbers[7],
      Values = values, LeadingSections = leading, TrailingSections = trailing,
    };
  }

  /// <summary>Writes a grid with all its sections.</summary>
  public static byte[] ToBytes(Surfer7GridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    file.CheckWritable();
    if (file.Version is not (1 or 2))
      throw new ArgumentException($"Surfer 7 grids have version 1 or 2, not {file.Version}.", nameof(file));
    if (file.LeadingSections.Any(static section => section.Tag == Surfer7Section.GridTag))
      throw new ArgumentException("A grid section ahead of the grid would be taken for it.", nameof(file));

    using var stream = new MemoryStream(checked(file.Values.Length * sizeof(double) + 128));
    using var writer = new BinaryWriter(stream);

    void Open(uint tag, int size) {
      writer.Write(tag);
      writer.Write(size);
    }

    void Write(IReadOnlyList<Surfer7Section> sections) {
      foreach (var section in sections) {
        Open(section.Tag, section.Data.Length);
        writer.Write(section.Data);
      }
    }

    Open(Surfer7Section.HeaderTag, sizeof(int));
    writer.Write(file.Version);
    Write(file.LeadingSections);
    Open(Surfer7Section.GridTag, _GRID_SIZE);
    writer.Write(file.Height);
    writer.Write(file.Width);
    var (low, high) = file.ValueRange();
    foreach (var number in new[] { file.MinimumX, file.MinimumY, file.ColumnSpacing, file.RowSpacing, low, high, file.Rotation, file.BlankValue })
      writer.Write(number);

    Open(Surfer7Section.DataTag, checked(file.Values.Length * sizeof(double)));
    for (var y = file.Height - 1; y >= 0; --y)
      foreach (var value in file.Values.AsSpan(y * file.Width, file.Width))
        writer.Write(double.IsNaN(value) ? file.BlankValue : value);

    Write(file.TrailingSections);
    return stream.ToArray();
  }

  /// <summary>Draws the grid in grey, with nodes that hold no data transparent.</summary>
  public static RawImage ToRawImage(Surfer7GridFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return SurferGridPicture.Draw(file);
  }

  /// <summary>Makes a grid of whole numbers from a picture's grey samples.</summary>
  public static Surfer7GridFile FromRawImage(RawImage image) {
    var samples = SurferGridPicture.Take(image);
    var bounds = samples.Bounds;

    double Spacing(string name, double minimum, double maximum, int count)
      => samples.Entries.TryGetValue(name, out var stated) ? stated : count > 1 ? (maximum - minimum) / (count - 1) : 1;

    return new() {
      Width = image.Width, Height = image.Height,
      MinimumX = bounds.MinimumX, MinimumY = bounds.MinimumY,
      ColumnSpacing = Spacing("XSize", bounds.MinimumX, bounds.MaximumX, image.Width),
      RowSpacing = Spacing("YSize", bounds.MinimumY, bounds.MaximumY, image.Height),
      Rotation = samples.Entries.GetValueOrDefault("Rotation"),
      MaximumZ = samples.MaximumZ, Values = samples.Values,
    };
  }
}

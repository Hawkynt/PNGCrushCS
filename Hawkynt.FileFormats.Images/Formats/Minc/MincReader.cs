using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Hdf5;
using FileFormat.NetCdf;

namespace FileFormat.Minc;

/// <summary>Reads MINC volumes: MINC 1, which is classic netCDF, and MINC 2, which is HDF5, both also under gzip.</summary>
public static class MincReader {

  /// <summary>The group of a MINC 2 file that holds everything else.</summary>
  internal const string Root = "minc-2.0";
  internal const string Image = "image";
  internal const string ImageMin = "image-min";
  internal const string ImageMax = "image-max";
  internal const string StandardVariable = "MINC standard variable";
  internal const string Unsigned = "unsigned";
  internal const string RealClass = "real___";

  /// <summary>How much is unpacked to see what gzip holds.</summary>
  private const int _PEEK_WINDOW = 1 << 16;

  /// <summary>How far into an HDF5 file the name of the group is looked for; it stands behind the first header.</summary>
  private const int _NAME_WINDOW = 1 << 20;

  /// <summary>Reads a file.</summary>
  public static MincFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("MINC file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Reads a file from its bytes.</summary>
  public static MincFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a file from its bytes.</summary>
  public static MincFile FromSpan(ReadOnlySpan<byte> data) {
    var isCompressed = IsGzip(data);
    if (isCompressed)
      data = _Unpack(data, Array.MaxLength, true);

    return NetCdfReader.IsClassic(data) ? new(NetCdfReader.FromSpan(data)) { IsCompressed = isCompressed }
      : Hdf5Storage.FindSignature(data) >= 0 ? new(Hdf5Reader.FromSpan(data)) { IsCompressed = isCompressed }
      : throw new InvalidDataException("A MINC file is a classic netCDF or an HDF5 file, and this is neither.");
  }

  internal static bool IsGzip(ReadOnlySpan<byte> data) => data.Length > 2 && data[0] == 0x1F && data[1] == 0x8B && data[2] == 8;

  /// <summary>Unpacks gzip up to some size. What is cut off gives what is left of it unless all is needed.</summary>
  private static byte[] _Unpack(ReadOnlySpan<byte> data, int most, bool needsAll) {
    using var result = new MemoryStream();
    try {
      using var gzip = new GZipStream(new MemoryStream(data.ToArray(), false), CompressionMode.Decompress);
      var buffer = new byte[1 << 14];
      while (result.Length < most && gzip.Read(buffer) is > 0 and var read)
        result.Write(buffer, 0, read);
    } catch (Exception failure) when (failure is InvalidDataException or IOException) {
      if (needsAll)
        throw new InvalidDataException($"The gzip around this volume does not unpack: {failure.Message}", failure);
    }

    return result.ToArray();
  }

  // ------------------------------------------------------------------------------------------
  // Telling MINC from other files of the same containers
  // ------------------------------------------------------------------------------------------

  /// <summary>Whether the bytes, which may be only the first of a file, are of a MINC volume.</summary>
  internal static bool IsMinc(ReadOnlySpan<byte> data) {
    if (IsGzip(data))
      data = _Unpack(data[..Math.Min(data.Length, _PEEK_WINDOW)], _PEEK_WINDOW, false);
    if (NetCdfReader.IsClassic(data))
      return NetCdfReader.TryReadHeader(data) is { } classic && _ImageOf(classic) != null;

    var start = Hdf5Storage.FindSignature(data);
    if (start < 0 || data[start..Math.Min(data.Length, start + _NAME_WINDOW)].IndexOf("minc-2.0"u8) < 0)
      return false;

    // Another file may mention the name. Where all of it is there it can be asked, else the name has to do.
    try {
      return _ImageOf(Hdf5Reader.FromSpan(data)) != null;
    } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
      return true;
    }
  }

  private static NetCdfVariable? _ImageOf(NetCdfFile file)
    => file.Variable(Image) is { DimensionIds.Count: > 0 } image
      && (image.TextOf("varid") == StandardVariable || image.DimensionIds.All(id => MincDimension.Known.Contains(file.Dimensions[id].Name)))
        ? image : null;

  private static Hdf5Dataset? _ImageOf(Hdf5File file) => file.Find($"/{Root}/{Image}/0/{Image}") as Hdf5Dataset;

  // ------------------------------------------------------------------------------------------
  // MINC 1
  // ------------------------------------------------------------------------------------------

  internal static MincImage[] ReadImages(NetCdfFile file) {
    if (_ImageOf(file) is not { } image)
      throw new InvalidDataException("This netCDF file has no variable called image with the dimensions of a MINC volume.");

    // libminc takes bytes for unsigned and everything else for signed where nothing is said.
    var isSigned = image.Type switch {
      NetCdfType.Byte => image.TextOf("signtype") == "signed__",
      NetCdfType.Short or NetCdfType.Int or NetCdfType.Int64 => image.TextOf("signtype") != Unsigned,
      _ => false,
    };
    var (kind, size) = (image.Type, NetCdfNumbers.SizeOf(image.Type));
    var type = (kind, isSigned) switch {
      (NetCdfType.Float, _) => MincDataType.Float32,
      (NetCdfType.Double, _) => MincDataType.Float64,
      (NetCdfType.Char, _) => throw new NotSupportedException("The voxels of this MINC volume are characters, which stand for no numbers."),
      _ => _WholeType(size, isSigned),
    };

    var dimensions = image.DimensionIds.Select(id => _Dimension(file, file.Dimensions[id])).ToArray();
    MincImage.Limit? Limit(string name) => file.Variable(name) is not { } limit ? null
      : _Limit(name, dimensions, limit.ReadNumbers(), [.. limit.DimensionIds.Select(id => file.Dimensions[id].Name)]);

    double[] Stated(string name) => image.Attribute(name) is not { } told ? []
      : told.Text != null ? told.Number is { } number ? [number] : []
      : [.. told.Numbers.Select(v => v < 0 && !isSigned && !NetCdfNumbers.IsFloatingPoint(told.Type) ? v + Math.Pow(2, 8 * NetCdfNumbers.SizeOf(told.Type)) : v)];

    return [
      new(Image, dimensions, type, size, [0], false, v => NetCdfNumbers.Read(v, kind, !isSigned), () => image.Data,
        _ValidRange(type, Stated("valid_range"), Stated("valid_min"), Stated("valid_max")), true, (Limit(ImageMin), Limit(ImageMax))),
    ];
  }

  private static MincDimension _Dimension(NetCdfFile file, NetCdfDimension dimension) {
    var length = _Length(dimension.Name, dimension.Length);
    var variable = file.Variable(dimension.Name);
    return _Dimension(dimension.Name, length, n => variable?.Attribute(n)?.Numbers, n => variable?.TextOf(n), () => variable!.ReadNumbers());
  }

  // ------------------------------------------------------------------------------------------
  // MINC 2
  // ------------------------------------------------------------------------------------------

  internal static MincImage[] ReadImages(Hdf5File file) {
    if (_ImageOf(file) is not { } full || file.Find("/" + Root) is not Hdf5Group root || root.Find(Image) is not Hdf5Group images)
      throw new InvalidDataException($"This HDF5 file has no dataset /{Root}/{Image}/0/{Image}, so it is no MINC volume.");
    if (full.Dimensions is not { Count: > 0 } lengths)
      throw new InvalidDataException("The image of this MINC volume has no dimensions.");

    var names = _Names(full, lengths.Count);
    if (names.Length != lengths.Count)
      throw new InvalidDataException($"The image of this MINC volume has {lengths.Count} dimensions and names for {names.Length}.");
    if (names.Distinct().Count() != names.Length)
      throw new InvalidDataException("The image of this MINC volume has the same dimension twice.");

    // Volumes that are not of real values have nothing that says what their numbers stand for: they are what they are.
    var hasReals = root.TextOf("class") is null or RealClass;
    var result = new List<MincImage>();
    foreach (var (level, group) in images.Links.Select(l => (int.TryParse(l.Name, out var n) && n is >= 0 and < 31 ? n : -1, Group: l.Name)).Where(static l => l.Item1 >= 0).OrderBy(static l => l.Item1))
      if (images.Find($"{group}/{Image}") is Hdf5Dataset dataset)
        result.Add(_Image(root, images, full, dataset, level, group, names, hasReals));

    return [.. result];
  }

  /// <summary>The names of the dimensions; what is left over from an image of more dimensions does not count.</summary>
  private static string[] _Names(Hdf5Dataset dataset, int count) => dataset.TextOf("dimorder")?.Split(',').Take(count).ToArray() ?? [];

  private static MincImage _Image(Hdf5Group root, Hdf5Group images, Hdf5Dataset full, Hdf5Dataset dataset, int level, string group, string[] names, bool hasReals) {
    var title = level == 0 ? Image : $"{Image}/{level}";
    if (dataset.Dimensions?.Count != names.Length)
      throw new InvalidDataException($"The MINC {title} does not have the {names.Length} dimensions of the full image.");

    var dimensions = names.Select((n, i) => _Dimension(root, n, _Length(n, dataset.Dimensions[i]), level)).ToList();
    var kind = dataset.Type;
    var (size, members, isComplex) = (kind.Size, new[] { 0 }, false);
    if (kind.Class == Hdf5TypeClass.Compound) {
      var parts = kind.Members;
      if (parts.Count == 0 || parts.Any(p => !p.Type.Encoded.AsSpan().SequenceEqual(parts[0].Type.Encoded)))
        throw new NotSupportedException($"The voxels of the MINC {title} are records of different types, which are no picture.");

      members = [.. parts.Select(static p => p.Offset)];
      isComplex = parts is [{ Name: "real" }, { Name: "imag" }];
      kind = parts[0].Type;
      if (!isComplex) {
        if (names.Contains(MincDimension.VECTOR))
          throw new NotSupportedException($"The voxels of the MINC {title} are vectors of records, which are no picture.");

        dimensions.Add(new(MincDimension.VECTOR, members.Length));
      }
    }

    if (!kind.IsNumber || !Enum.TryParse<MincDataType>(kind.ToString(), out var type))
      throw new NotSupportedException($"The voxels of the MINC {title} are of the type {kind}, which is not read.");

    double[] Stated(string name) => full.Attribute(name)?.Numbers ?? [];
    MincImage.Limit? Limit(string name) {
      if (images.Find($"{group}/{name}") is not Hdf5Dataset { Type.IsNumber: true } limit)
        return null;

      var data = limit.ReadData();
      var values = new double[data.Length / limit.Type.Size];
      for (var i = 0; i < values.Length; ++i)
        values[i] = limit.Type.ReadNumber(data.AsSpan(i * limit.Type.Size, limit.Type.Size));

      // Without names they are those of the image, from the first on.
      var rank = limit.Dimensions?.Count ?? 0;
      return _Limit(name, dimensions, values, _Names(limit, rank) is { Length: > 0 } own ? own : [.. names.Take(rank)]);
    }

    return new(title, dimensions, type, size, members, isComplex, kind.ReadNumber, dataset.ReadData,
      _ValidRange(type, Stated("valid_range"), Stated("valid_min"), Stated("valid_max")), hasReals, hasReals ? (Limit(ImageMin), Limit(ImageMax)) : (null, null)) {
      Labels = kind.Names, Compression = dataset.Compression,
    };
  }

  private static MincDimension _Dimension(Hdf5Group root, string name, int length, int level) {
    var variable = root.Find($"dimensions/{name}") as Hdf5Dataset;
    var result = _Dimension(name, length, n => variable?.Attribute(n)?.Numbers, n => variable?.TextOf(n), () => {
      if (!variable!.Type.IsNumber)
        return [];

      var data = variable.ReadData();
      return [.. Enumerable.Range(0, data.Length / variable.Type.Size).Select(i => variable.Type.ReadNumber(data.AsSpan(i * variable.Type.Size, variable.Type.Size)))];
    });

    // Each voxel of a smaller image is the mean of 2, 4, 8 and so on in every direction, and lies in their middle.
    var merged = 1 << level;
    return level == 0 ? result : result with { Start = result.Start + result.Step * (merged - 1) / 2, Step = result.Step * merged, Positions = null };
  }

  // ------------------------------------------------------------------------------------------
  // Both
  // ------------------------------------------------------------------------------------------

  private static int _Length(string name, long length) => length <= int.MaxValue ? (int)length : throw new NotSupportedException($"The MINC dimension {name} has a length of {length}, more than fit into one array.");

  private static MincDataType _WholeType(int size, bool isSigned) => (size, isSigned) switch {
    (1, true) => MincDataType.Int8,
    (1, false) => MincDataType.UInt8,
    (2, true) => MincDataType.Int16,
    (2, false) => MincDataType.UInt16,
    (4, true) => MincDataType.Int32,
    (4, false) => MincDataType.UInt32,
    (_, true) => MincDataType.Int64,
    _ => MincDataType.UInt64,
  };

  private static MincDimension _Dimension(string name, int length, Func<string, double[]?> numbers, Func<string, string?> text, Func<double[]> values) {
    var result = new MincDimension(name, length) { Units = text("units") };
    result = result with {
      Start = numbers("start") is [var start, ..] ? start : result.Start,
      Step = numbers("step") is [var step, ..] ? step : result.Step,
      DirectionCosines = numbers("direction_cosines") is { Length: 3 } cosines ? cosines : result.DirectionCosines,
    };
    return text("spacing") == "irregular" && values() is var places && places.Length == length && length > 0 ? result with { Positions = places } : result;
  }

  /// <summary>The range of the stored numbers that count: what is stated, or else all the type has.</summary>
  private static (double, double) _ValidRange(MincDataType type, double[] range, double[] least, double[] most) {
    var bits = type switch {
      MincDataType.Int8 or MincDataType.UInt8 => 8,
      MincDataType.Int16 or MincDataType.UInt16 => 16,
      MincDataType.Int32 or MincDataType.UInt32 => 32,
      _ => 64,
    };
    var (lowest, highest) = type switch {
      MincDataType.Float16 or MincDataType.Float32 => (float.MinValue, float.MaxValue),
      MincDataType.Float64 => (double.MinValue, double.MaxValue),
      MincDataType.Int8 or MincDataType.Int16 or MincDataType.Int32 or MincDataType.Int64 => (-Math.Pow(2, bits - 1), Math.Pow(2, bits - 1) - 1),
      _ => (0, Math.Pow(2, bits) - 1),
    };
    (lowest, highest) = range is [var first, var last] ? (first, last) : (least is [var low, ..] ? low : lowest, most is [var high, ..] ? high : highest);
    if (lowest > highest)
      (lowest, highest) = (highest, lowest);

    return type switch {
      MincDataType.Float16 or MincDataType.Float32 => ((float)lowest, (float)highest),
      MincDataType.Float64 => (lowest, highest),
      _ => (Math.Truncate(lowest), Math.Truncate(highest)),
    };
  }

  private static MincImage.Limit _Limit(string name, IReadOnlyList<MincDimension> dimensions, double[] values, string[] names) {
    var axes = names.Select(n => Enumerable.Range(0, dimensions.Count).FirstOrDefault(i => dimensions[i].Name == n, -1)).ToArray();
    if (axes.Contains(-1) || axes.Distinct().Count() != axes.Length)
      throw new InvalidDataException($"The MINC {name} differs along {string.Join(',', names)}, which are not dimensions of the image.");

    var expected = axes.Aggregate(1L, (product, i) => Math.Min(product * dimensions[i].Length, int.MaxValue));
    return values.Length == expected ? new(values, axes) : throw new InvalidDataException($"The MINC {name} has {values.Length} values instead of {expected}.");
  }
}

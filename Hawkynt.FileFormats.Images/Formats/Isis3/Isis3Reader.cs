using System;
using System.IO;
using System.Text;
using FileFormat.Tiff;

namespace FileFormat.Isis3;

/// <summary>Reads ISIS3 cubes: a label with its samples behind it, or a label that names the file they are in.</summary>
public static class Isis3Reader {

  /// <summary>Reads a cube by its name, along with the file its label puts the samples in.</summary>
  public static Isis3File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("ISIS cube not found.", file.FullName);

    var content = File.ReadAllBytes(file.FullName);
    var label = _Label(content);
    if (_DataFileName(label) is not { } name)
      return _Assemble(label, content, null, null);

    // The label is data like any other, and gets no file but one beside it.
    if (!IsPlainName(name))
      throw new InvalidDataException($"The ISIS cube label puts the samples in {name}. Only a file beside the label is read.");

    var data = new FileInfo(Path.Combine(file.DirectoryName!, name));
    return data.Exists
      ? _Assemble(label, content, name, File.ReadAllBytes(data.FullName))
      : throw new FileNotFoundException($"The samples of the ISIS cube are in {name}, which is not beside its label.", data.FullName);
  }

  /// <summary>Reads a cube that has its samples behind the label.</summary>
  public static Isis3File FromSpan(ReadOnlySpan<byte> data) {
    var label = _Label(data);
    return _DataFileName(label) is { } name
      ? throw new InvalidDataException($"This is the label of an ISIS cube. The samples are in {name} beside it, and the label has to be opened by name.")
      : _Assemble(label, data.ToArray(), null, null);
  }

  /// <summary>Puts a cube together from a label and the bytes of the file it names.</summary>
  /// <param name="label">The bytes of the label.</param>
  /// <param name="data">The bytes of the file with the samples.</param>
  public static Isis3File FromParts(byte[] label, byte[] data) {
    ArgumentNullException.ThrowIfNull(label);
    ArgumentNullException.ThrowIfNull(data);
    var parsed = _Label(label);
    return _Assemble(parsed, label, _DataFileName(parsed) ?? throw new InvalidDataException("The ISIS cube label names no file for the samples: they are behind it."), data);
  }

  /// <summary>Whether a name is one of a file beside the label and leads nowhere else, on any system.</summary>
  internal static bool IsPlainName(string name)
    => name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(['/', '\\', ':']) < 0 && !Array.Exists(name.ToCharArray(), char.IsControl);

  private static Isis3Section _Label(ReadOnlySpan<byte> data) {
    if (!Isis3LabelParser.IsStart(data))
      throw new InvalidDataException(data.StartsWith("CCSD3ZF"u8)
        ? "This is a cube of ISIS2 and not of ISIS3."
        : "This is no ISIS3 cube: it does not open with Object = IsisCube. Where the samples are in a file of their own, the .lbl file beside it has to be opened.");

    return Isis3LabelParser.Parse(data);
  }

  private static string? _DataFileName(Isis3Section label) {
    var core = _Core(label);
    return core.Keyword("^DnFile") is { } other
      ? throw new InvalidDataException($"This ISIS cube has no samples of its own but uses those of the cube {other.Value}, which has to be opened instead.")
      : core.Keyword("^Core") is { Value.Length: > 0 } name ? _FileName(name.Value) : null;
  }

  /// <summary>File names outside of ASCII are in UTF-8; the rest of the label is read a character a byte.</summary>
  private static string _FileName(string text) {
    try {
      return new UTF8Encoding(false, true).GetString(Encoding.Latin1.GetBytes(text));
    } catch (DecoderFallbackException) {
      return text;
    }
  }

  private static Isis3Section _Core(Isis3Section label)
    => label.Section("IsisCube")?.Section("Core") ?? throw new InvalidDataException("The ISIS cube label has no Core, which says how large the cube is.");

  private static Isis3File _Assemble(Isis3Section label, byte[] content, string? dataName, byte[]? data) {
    var core = _Core(label);
    var dimensions = core.Section("Dimensions") ?? throw new InvalidDataException("The ISIS cube label has no Dimensions.");
    var pixels = core.Section("Pixels");
    var samples = _Whole(dimensions, "Samples");
    var lines = _Whole(dimensions, "Lines");
    var bands = _Whole(dimensions, "Bands");

    // GDAL takes samples without a type for fractions, and those without a byte order for high byte first.
    var typeName = pixels?.Keyword("Type")?.Value ?? "";
    var type = Isis3PixelType.Real;
    if (typeName.Length > 0 && (!Enum.TryParse(typeName, true, out type) || !Enum.IsDefined(type) || char.IsDigit(typeName[0])))
      throw new InvalidDataException($"There are no ISIS cubes of {typeName} samples.");

    var isLittleEndian = "Lsb".Equals(pixels?.Keyword("ByteOrder")?.Value, StringComparison.OrdinalIgnoreCase);
    var stored = data ?? content;
    var start = core.Keyword("StartByte") is { } first ? first.Number is >= 0 and <= long.MaxValue / 2 and var at && double.IsInteger(at) ? Math.Max(0, (long)at - 1) : throw new InvalidDataException($"An ISIS cube cannot have its samples at byte {first.Value}.") : 0;
    var size = Isis3File.SizeOf(type);
    Isis3Layout layout;
    switch (core.Keyword("Format")?.Value) {
      case { } format when format.Equals("BandSequential", StringComparison.OrdinalIgnoreCase):
        layout = new(samples, lines, bands, size, start, samples, 1);
        break;
      case { } format when format.Equals("Tile", StringComparison.OrdinalIgnoreCase):
        layout = new(samples, lines, bands, size, start, _Whole(core, "TileSamples"), _Whole(core, "TileLines"));
        break;
      case { } format when format.Equals("GeoTIFF", StringComparison.OrdinalIgnoreCase):
        stored = _FromTiff(data ?? throw new InvalidDataException("The ISIS cube label says that the samples are in a GeoTIFF, but not in which."), samples, lines, bands, type);
        layout = new(samples, lines, bands, size, 0, samples, 1);
        isLittleEndian = true;
        break;
      case var other:
        throw new InvalidDataException($"There are no ISIS cubes with samples laid out as \"{other}\".");
    }

    layout.Check(stored.Length);
    return new(label, layout, type, isLittleEndian, stored) {
      Content = content,
      DataFileName = dataName,
      DataFile = data,
      Base = _Factor(pixels, "Base", 0),
      Multiplier = _Factor(pixels, "Multiplier", 1),
    };
  }

  private static int _Whole(Isis3Section section, string name)
    => section.Keyword(name) is not { } keyword ? throw new InvalidDataException($"The ISIS cube label does not state {name}.")
      : keyword.Number is >= 1 and <= int.MaxValue and var value && double.IsInteger(value) ? (int)value
      : throw new InvalidDataException($"An ISIS cube cannot have {name} = {keyword.Value}.");

  private static double _Factor(Isis3Section? pixels, string name, double usual)
    => pixels?.Keyword(name) is not { } keyword ? usual
      : keyword.Number ?? throw new InvalidDataException($"An ISIS cube cannot have {name} = {keyword.Value}.");

  /// <summary>Takes the samples out of a GeoTIFF, band after band, low byte first.</summary>
  private static byte[] _FromTiff(byte[] data, int samples, int lines, int bands, Isis3PixelType type) {
    var tiff = TiffReader.FromBytes(data);
    var size = Isis3File.SizeOf(type);
    var format = type switch {
      Isis3PixelType.Real or Isis3PixelType.Double => 3,
      Isis3PixelType.SignedWord => 2,
      _ => 1,
    };
    if ((tiff.Width, tiff.Height, tiff.SamplesPerPixel, tiff.BitsPerSample, tiff.SampleFormat) != (samples, lines, bands, size * 8, format))
      throw new InvalidDataException($"The ISIS cube label states {samples}x{lines} samples in {bands} band(s) of type {type}, and the GeoTIFF beside it has {tiff.Width}x{tiff.Height} in {tiff.SamplesPerPixel} of {tiff.BitsPerSample} bits.");

    var count = samples * lines;
    var pixels = tiff.PixelData;
    if (bands == 1 || pixels.Length < (long)count * bands * size)
      return pixels;

    var result = new byte[pixels.Length];
    for (var band = 0; band < bands; ++band)
      for (var i = 0; i < count; ++i)
        pixels.AsSpan((i * bands + band) * size, size).CopyTo(result.AsSpan((band * count + i) * size));

    return result;
  }
}

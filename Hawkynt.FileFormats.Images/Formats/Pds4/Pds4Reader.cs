using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace FileFormat.Pds4;

/// <summary>Reads PDS4 products: a label, and the files beside it that it names.</summary>
public static class Pds4Reader {

  private static readonly (string Name, Pds4SpecialConstant Kind)[] _constants = [
    ("saturated_constant", Pds4SpecialConstant.Saturated),
    ("missing_constant", Pds4SpecialConstant.Missing),
    ("error_constant", Pds4SpecialConstant.Error),
    ("invalid_constant", Pds4SpecialConstant.Invalid),
    ("unknown_constant", Pds4SpecialConstant.Unknown),
    ("not_applicable_constant", Pds4SpecialConstant.NotApplicable),
    ("high_instrument_saturation", Pds4SpecialConstant.HighInstrumentSaturation),
    ("high_representation_saturation", Pds4SpecialConstant.HighRepresentationSaturation),
    ("low_instrument_saturation", Pds4SpecialConstant.LowInstrumentSaturation),
    ("low_representation_saturation", Pds4SpecialConstant.LowRepresentationSaturation),
  ];

  /// <summary>Reads a product by the name of its label, along with the files the label puts its arrays and pictures in.</summary>
  /// <remarks>
  /// Archives offer the parts of a product one by one, and a browse picture is often left behind. What is in files that
  /// are not there is passed over, as long as anything is left, and named by <see cref="Pds4File.MissingFiles"/>.
  /// </remarks>
  public static Pds4File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PDS4 label not found.", file.FullName);

    return _Assemble(File.ReadAllBytes(file.FullName), name => {
      var data = new FileInfo(Path.Combine(file.DirectoryName!, name));
      return data.Exists ? File.ReadAllBytes(data.FullName) : null;
    });
  }

  /// <summary>Refuses a label without its name: its data is in files beside it.</summary>
  public static Pds4File FromSpan(ReadOnlySpan<byte> data)
    => _Assemble(data.ToArray(), static name => throw new InvalidDataException($"This is the label of a PDS4 product. Its data is in {name} beside it, and the label has to be opened by name."));

  /// <summary>Puts a product together from a label and the bytes of the files it names.</summary>
  /// <param name="label">The bytes of the label.</param>
  /// <param name="files">The bytes of the files by their names.</param>
  public static Pds4File FromParts(byte[] label, IReadOnlyDictionary<string, byte[]> files) {
    ArgumentNullException.ThrowIfNull(label);
    ArgumentNullException.ThrowIfNull(files);
    return _Assemble(label, files.GetValueOrDefault);
  }

  /// <summary>Reads what a label says of its arrays without any of their data, or returns <c>null</c> where it is none or cut off.</summary>
  internal static IReadOnlyList<Pds4Array>? TryReadArrays(ReadOnlySpan<byte> label) {
    try {
      return Pds4Label.IsStart(label) ? [.. _Contents(Pds4Label.Parse(label).Root!, null).OfType<Pds4Array>()] : null;
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Whether a name is one of a file beside the label and leads nowhere else, on any system.</summary>
  internal static bool IsPlainName(string name)
    => name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(['/', '\\', ':']) < 0 && !Array.Exists(name.ToCharArray(), char.IsControl);

  private static Pds4File _Assemble(byte[] content, Func<string, byte[]?> load) {
    var document = Pds4Label.Parse(content);
    var files = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
    var contents = _Contents(document.Root!, name => {
      if (files.TryGetValue(name, out var known))
        return known;

      // The label is data like any other, and gets no file but one beside it.
      return files[name] = IsPlainName(name) ? load(name) : throw new InvalidDataException($"The PDS4 label puts data in {name}. Only a file beside the label is read.");
    });
    var missing = files.Where(static f => f.Value == null).Select(static f => f.Key).ToArray();
    return contents.Count > 0 ? new(document, content, files.Where(static f => f.Value != null).ToDictionary(static f => f.Key, static f => f.Value!), missing, contents)
      : missing.Length > 0 ? throw new FileNotFoundException($"The PDS4 label puts data in {string.Join(" and ", missing)}, which is not beside it.", missing[0])
      : throw new InvalidDataException("The PDS4 label describes no array and no picture. Tables and texts are not shown.");
  }

  /// <summary>The arrays and pictures of all file areas, in the order of the label.</summary>
  /// <param name="product">The outermost element of the label.</param>
  /// <param name="load">Gets the bytes of a file, <c>null</c> for one that is not there. Without it, only what the label says is read.</param>
  private static List<object> _Contents(XElement product, Func<string, byte[]?>? load) {
    var result = new List<object>();
    var areas = product.Elements().Where(static e => e.Name.LocalName.StartsWith("File_Area_", StringComparison.Ordinal)).ToArray();
    var arrays = areas.SelectMany(static a => a.Elements()).Where(_IsArray).ToArray();
    var identifiers = arrays.Select(static a => a.TextAt("local_identifier")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
    var settings = Pds4Label.DisplaySettings(product).ToArray();

    // Settings that name no array of the label are meant for all that have none of their own.
    var general = Array.Find(settings, s => Pds4Label.ReferenceOf(s) is not { } reference || !identifiers.Contains(reference));
    foreach (var area in areas)
      foreach (var element in area.Elements()) {
        var isImage = element.Name.LocalName == "Encoded_Image";
        if (!isImage && !_IsArray(element))
          continue;

        var name = area.TextAt("File", "file_name") ?? throw new InvalidDataException("The PDS4 label does not say which file its data is in.");
        var data = load?.Invoke(name);
        if (load != null && data == null)
          continue;

        if (isImage)
          result.Add(_Image(element, name, data));
        else {
          var identifier = element.TextAt("local_identifier");
          result.Add(_Array(element, name, data, Array.Find(settings, s => identifier != null && Pds4Label.ReferenceOf(s).IsSame(identifier)) ?? general));
        }
      }

    return result;
  }

  private static bool _IsArray(XElement element) => element.Name.LocalName is "Array" || element.Name.LocalName.StartsWith("Array_", StringComparison.Ordinal);

  private static long _Offset(XElement element)
    => element.TextAt("offset") is not { } text ? 0
      : long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ? offset
      : throw new InvalidDataException($"A PDS4 product cannot have data at byte {text}.");

  private static Pds4EncodedImage _Image(XElement element, string name, byte[]? data) {
    var standard = element.TextAt("encoding_standard_id") ?? "";
    if (standard is not ("GIF" or "J2C" or "JP2" or "JPEG" or "PNG" or "TIFF"))
      throw new InvalidDataException($"Pictures of a PDS4 product stored as \"{standard}\" are not read.");

    var offset = _Offset(element);
    long? length = long.TryParse(element.TextAt("object_length"), NumberStyles.None, CultureInfo.InvariantCulture, out var stated) ? stated : null;
    if (data != null && (offset >= data.Length || length > data.Length - offset))
      throw new InvalidDataException($"The PDS4 label states a picture at byte {offset} of {name}, which ends before it does.");

    return new(name, offset, standard) { Length = length };
  }

  private static Pds4Array _Array(XElement element, string name, byte[]? data, XElement? settings) {
    if (element.TextAt("axis_index_order") is { } order && !order.IsSame("Last Index Fastest"))
      throw new InvalidDataException($"A PDS4 array with the axis order \"{order}\" is not read.");

    var typeName = element.TextAt("Element_Array", "data_type") ?? "";
    if (!Enum.TryParse(typeName, true, out Pds4DataType type) || !Enum.IsDefined(type) || !char.IsAsciiLetter(typeName[0]))
      throw new InvalidDataException($"PDS4 arrays of {(typeName.Length > 0 ? typeName : "elements without a type")} are not read.");

    var axes = _Axes(element);
    var (line, sample) = _RowsAndColumns(axes, settings.At("Display_Direction"));
    var constants = element.At("Special_Constants");
    return new(
      element.Name.LocalName, name, data, _Offset(element), type, axes, line, sample,
      settings.TextAt("Display_Direction", "vertical_display_direction").IsSame("Bottom to Top"),
      settings.TextAt("Display_Direction", "horizontal_display_direction").IsSame("Right to Left"),
      _constants.Where(c => constants.TextAt(c.Name) != null).Select(c => (c.Kind, constants.TextAt(c.Name)!)),
      _Mask(element.TextAt("Object_Statistics", "bit_mask"), type)) {
      Name = element.TextAt("name"),
      LocalIdentifier = element.TextAt("local_identifier"),
      Unit = element.TextAt("Element_Array", "unit"),
      ScalingFactor = _Factor(element, "scaling_factor", 1),
      ValueOffset = _Factor(element, "value_offset", 0),
      MissingConstant = constants.TextAt("missing_constant"),
      ColorBands = axes.Length == 3 ? _Colors(settings.At("Color_Display_Settings"), axes[3 - line - sample]) : null,
    };
  }

  private static double _Factor(XElement element, string name, double usual)
    => element.TextAt("Element_Array", name) is not { } text ? usual
      : Pds4Elements.NumberOf(text) is { } number && double.IsFinite(number) ? number
      : throw new InvalidDataException($"A PDS4 array cannot have the {name} {text}.");

  private static Pds4Axis[] _Axes(XElement element) {
    var stated = element.All("Axis_Array").ToArray();
    if (stated.Length == 0 || element.TextAt("axes") is { } count && count != stated.Length.ToString(CultureInfo.InvariantCulture))
      throw new InvalidDataException($"The PDS4 label states {element.TextAt("axes") ?? "no"} axes and describes {stated.Length}.");

    var result = new Pds4Axis[stated.Length];
    foreach (var axis in stated) {
      var name = axis.TextAt("axis_name") ?? "";
      if (!int.TryParse(axis.TextAt("elements"), NumberStyles.None, CultureInfo.InvariantCulture, out var elements) || elements < 1)
        throw new InvalidDataException($"An axis of a PDS4 array cannot have {axis.TextAt("elements") ?? "an unknown number of"} elements.");
      if (!int.TryParse(axis.TextAt("sequence_number"), NumberStyles.None, CultureInfo.InvariantCulture, out var place) || place < 1 || place > result.Length || result[place - 1].Elements != 0)
        throw new InvalidDataException($"The axes of a PDS4 array are not in an order: {name} has the number {axis.TextAt("sequence_number") ?? "nothing"}.");

      result[place - 1] = new(name, elements);
    }

    return result;
  }

  /// <summary>Finds the axes a picture is made of: those the label wants shown, those with the usual names, or the last two.</summary>
  private static (int Line, int Sample) _RowsAndColumns(Pds4Axis[] axes, XElement? direction) {
    if (axes.Length == 1)
      return (-1, 0);

    var line = Array.FindIndex(axes, a => a.Name.IsSame(direction.TextAt("vertical_display_axis")));
    var sample = Array.FindIndex(axes, a => a.Name.IsSame(direction.TextAt("horizontal_display_axis")));
    if (line >= 0 && sample >= 0 && line != sample)
      return (line, sample);

    line = Array.FindIndex(axes, static a => a.Name.StartsWith("Line", StringComparison.OrdinalIgnoreCase));
    sample = Array.FindIndex(axes, static a => a.Name.StartsWith("Sample", StringComparison.OrdinalIgnoreCase));
    return line >= 0 && sample >= 0 ? (line, sample) : (axes.Length - 2, axes.Length - 1);
  }

  /// <summary>Which bits of a whole number count: a mask is written in binary digits, the highest first.</summary>
  private static ulong _Mask(string? text, Pds4DataType type) {
    if (text == null || !Pds4Elements.IsWhole(type))
      return ulong.MaxValue;
    if (text.Length > Pds4Elements.SizeOf(type) * 8 || text.Any(static c => c is not ('0' or '1')))
      throw new InvalidDataException($"A PDS4 array of type {type} cannot have the bit mask {text}.");

    return text.Contains('0') || text.Length < Pds4Elements.SizeOf(type) * 8 ? Convert.ToUInt64(text, 2) : ulong.MaxValue;
  }

  private static (int Red, int Green, int Blue)? _Colors(XElement? settings, Pds4Axis axis) {
    int Band(string name) => int.TryParse(settings.TextAt(name), NumberStyles.None, CultureInfo.InvariantCulture, out var band) && band <= axis.Elements ? band - 1 : -1;
    return settings.TextAt("color_display_axis").IsSame(axis.Name) && (Band("red_channel_band"), Band("green_channel_band"), Band("blue_channel_band")) is (>= 0, >= 0, >= 0) and var bands ? bands : null;
  }
}

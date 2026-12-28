using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FileFormat.Pds4;

/// <summary>Writes PDS4 products: a label, and the files with its arrays and pictures beside it.</summary>
public static class Pds4Writer {

  private const string _PLACEHOLDER = "unknown";

  /// <summary>What a label has to say of any product, with everything that is not known left open.</summary>
  private const string _TEMPLATE = """
    <?xml-model href="https://pds.nasa.gov/pds4/pds/v1/PDS4_PDS_1O00.sch" schematypens="http://purl.oclc.org/dsdl/schematron"?>
    <?xml-model href="https://pds.nasa.gov/pds4/disp/v1/PDS4_DISP_1O00_1510.sch" schematypens="http://purl.oclc.org/dsdl/schematron"?>
    <Product_Observational xmlns="http://pds.nasa.gov/pds4/pds/v1" xmlns:disp="http://pds.nasa.gov/pds4/disp/v1" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:schemaLocation="http://pds.nasa.gov/pds4/pds/v1 https://pds.nasa.gov/pds4/pds/v1/PDS4_PDS_1O00.xsd http://pds.nasa.gov/pds4/disp/v1 https://pds.nasa.gov/pds4/disp/v1/PDS4_DISP_1O00_1510.xsd">
      <Identification_Area>
        <logical_identifier />
        <version_id>1.0</version_id>
        <title />
        <information_model_version>1.24.0.0</information_model_version>
        <product_class>Product_Observational</product_class>
      </Identification_Area>
      <Observation_Area>
        <Time_Coordinates>
          <start_date_time xsi:nil="true" nilReason="unknown" />
          <stop_date_time xsi:nil="true" nilReason="unknown" />
        </Time_Coordinates>
        <Investigation_Area>
          <name>unknown</name>
          <type>Mission</type>
          <Internal_Reference>
            <lid_reference>urn:nasa:pds:context:investigation:mission.unknown</lid_reference>
            <reference_type>data_to_investigation</reference_type>
          </Internal_Reference>
        </Investigation_Area>
        <Observing_System>
          <Observing_System_Component>
            <name>unknown</name>
            <type>Instrument</type>
          </Observing_System_Component>
        </Observing_System>
        <Target_Identification>
          <name>unknown</name>
          <type>Planet</type>
        </Target_Identification>
        <Discipline_Area />
      </Observation_Area>
    </Product_Observational>
    """;

  /// <summary>The bytes of the label.</summary>
  public static byte[] ToBytes(Pds4File file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Label[..];
  }

  /// <summary>Writes the files with arrays and pictures beside a label, under the names the label gives them.</summary>
  public static void WriteCompanions(Pds4File file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    foreach (var name in file.Files.Keys)
      if (!Pds4Reader.IsPlainName(name) || name.Equals(target.Name, StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException($"The PDS4 label puts data in {name}, which cannot be written beside {target.Name}.");

    foreach (var (name, data) in file.Files)
      File.WriteAllBytes(Path.Combine(target.DirectoryName!, name), data);
  }

  /// <summary>Writes the label of a product with one array.</summary>
  /// <param name="source">The text of a label whose description is taken over, or <c>null</c> for none.</param>
  internal static byte[] Label(
    int width, int height, int bands, Pds4DataType type, double scale, double offset, double? missing, string? unit, Pds4Interleave interleave,
    string dataFileName, byte[] data, string? source, string identifier) {
    var document = _Source(source) ?? _Template(dataFileName);
    var product = document.Root!;

    // The names of the elements come in the namespace of the product; their prefix is up to the label.
    var pds = product.Name.Namespace;
    XElement New(string name, params object?[] content) => new(pds + name, content);
    XElement Text(string name, object value) => New(name, Convert.ToString(value, CultureInfo.InvariantCulture));
    XElement InBytes(string name, long value) => New(name, new XAttribute("unit", "byte"), value.ToString(CultureInfo.InvariantCulture));

    var axes = (bands > 1, interleave) switch {
      (false, _) => new[] { ("Line", height), ("Sample", width) },
      (_, Pds4Interleave.BandSequential) => [("Band", bands), ("Line", height), ("Sample", width)],
      (_, Pds4Interleave.LineInterleaved) => [("Line", height), ("Band", bands), ("Sample", width)],
      _ => [("Line", height), ("Sample", width), ("Band", bands)],
    };
    var area = New(
      "File_Area_Observational",
      New(
        "File",
        Text("file_name", dataFileName),
        InBytes("file_size", data.Length),
        Text("md5_checksum", Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant())),
      New(
        bands > 1 ? "Array_3D_Image" : "Array_2D_Image",
        Text("local_identifier", identifier),
        InBytes("offset", 0),
        Text("axes", axes.Length),
        Text("axis_index_order", "Last Index Fastest"),
        New(
          "Element_Array",
          Text("data_type", type),
          string.IsNullOrWhiteSpace(unit) ? null : Text("unit", unit),
          scale == 1 ? null : Text("scaling_factor", scale.ToString("R", CultureInfo.InvariantCulture)),
          offset == 0 ? null : Text("value_offset", offset.ToString("R", CultureInfo.InvariantCulture))),
        axes.Select((a, i) => New("Axis_Array", Text("axis_name", a.Item1), Text("elements", a.Item2), Text("sequence_number", i + 1))),
        missing is { } constant ? New("Special_Constants", Text("missing_constant", Pds4Elements.TextOf(constant, type))) : null));

    // The files of the source are described no more, and neither is how to show them.
    var areas = product.Elements().Where(static e => e.Name.LocalName.StartsWith("File_Area_", StringComparison.Ordinal)).ToArray();
    if (areas.Length > 0)
      areas[0].AddBeforeSelf(area);
    else
      product.Add(area);

    areas.Remove();
    Pds4Label.DisplaySettings(product).ToArray().Remove();
    _Discipline(product).AddFirst(_Display(product, identifier, bands == 3));
    return _Serialize(document);
  }

  /// <summary>The label a picture brought along, or <c>null</c> where it is none of an observational product.</summary>
  private static XDocument? _Source(string? text) {
    if (string.IsNullOrWhiteSpace(text))
      return null;

    try {
      // The text is no longer in the encoding its declaration names.
      var document = Pds4Label.Parse(Encoding.UTF8.GetBytes(text));
      document.Declaration = null;

      // A second prefix for the namespace that needs none would be put before every element.
      if (document.Root!.GetDefaultNamespace() == document.Root.Name.Namespace)
        document.Root.Attributes().Where(a => a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.Xmlns && a.Value == document.Root.Name.NamespaceName).ToArray().Remove();

      return document.Root.Name.LocalName == "Product_Observational" && document.Root.At("Observation_Area") != null ? document : null;
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static XDocument _Template(string dataFileName) {
    var document = XDocument.Parse(_TEMPLATE);
    var identification = document.Root.At("Identification_Area")!;
    var stem = Path.GetFileNameWithoutExtension(dataFileName);

    // Identifiers are made of small letters, digits, and three signs.
    var name = string.Concat(stem.ToLowerInvariant().Select(static c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '.' or '_' ? c : '_'));
    identification.At("logical_identifier")!.Value = $"urn:nasa:pds:{_PLACEHOLDER}:data:{(name.Length > 200 ? name[..200] : name)}";
    identification.At("title")!.Value = stem;
    return document;
  }

  /// <summary>Finds the place for descriptions that are common to one discipline, which comes last of all observations.</summary>
  private static XElement _Discipline(XElement product) {
    var observation = product.At("Observation_Area")!;
    if (observation.At("Discipline_Area") is { } found)
      return found;

    var result = new XElement(observation.Name.Namespace + "Discipline_Area");
    observation.Add(result);
    return result;
  }

  /// <summary>Says which way the array is up, and which bands are the colours.</summary>
  private static XElement _Display(XElement product, string identifier, bool isColor) {
    var disp = Pds4Label.Display;
    var pds = product.Name.Namespace;
    return new(
      disp + "Display_Settings",
      product.GetPrefixOfNamespace(disp) == null ? new XAttribute(XNamespace.Xmlns + "disp", disp) : null,
      new XElement(
        pds + "Local_Internal_Reference",
        new XElement(pds + "local_identifier_reference", identifier),
        new XElement(pds + "local_reference_type", "display_settings_to_array")),
      new XElement(
        disp + "Display_Direction",
        new XElement(disp + "horizontal_display_axis", "Sample"),
        new XElement(disp + "horizontal_display_direction", "Left to Right"),
        new XElement(disp + "vertical_display_axis", "Line"),
        new XElement(disp + "vertical_display_direction", "Top to Bottom")),
      isColor
        ? new XElement(
          disp + "Color_Display_Settings",
          new XElement(disp + "color_display_axis", "Band"),
          new XElement(disp + "red_channel_band", 1),
          new XElement(disp + "green_channel_band", 2),
          new XElement(disp + "blue_channel_band", 3))
        : null);
  }

  private static byte[] _Serialize(XDocument document) {
    using var stream = new MemoryStream();
    using (var writer = XmlWriter.Create(stream, new() { Encoding = new UTF8Encoding(false), Indent = true, NewLineChars = "\n" }))
      document.Save(writer);

    stream.WriteByte((byte)'\n');
    return stream.ToArray();
  }
}

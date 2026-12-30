using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FileFormat.Pds4;

/// <summary>Finds its way through a label. Elements go by their names alone, since every label is free in its prefixes.</summary>
internal static class Pds4Label {

  public static readonly XNamespace Common = "http://pds.nasa.gov/pds4/pds/v1";
  public static readonly XNamespace Display = "http://pds.nasa.gov/pds4/disp/v1";

  /// <summary>The products that have file areas with arrays or pictures in them.</summary>
  private static readonly string[] _products = ["Product_Observational", "Product_Browse", "Product_Thumbnail", "Product_Ancillary"];

  /// <summary>How deep elements may lie in each other. Labels need a tenth of it, and a tree takes ever longer to grow the deeper it is.</summary>
  private const int _DEEPEST = 256;

  /// <summary>Whether a text opens with one of the products, behind any declaration, instruction or comment.</summary>
  public static bool IsStart(ReadOnlySpan<byte> text) {
    if (text.StartsWith("\uFEFF"u8))
      text = text[3..];

    for (; ; ) {
      text = text.TrimStart(" \t\r\n"u8);
      var end = text.StartsWith("<!--"u8) ? "-->"u8 : text.StartsWith("<?"u8) ? "?>"u8 : default;
      if (end.IsEmpty)
        break;

      var length = text.IndexOf(end);
      if (length < 0)
        return false;

      text = text[(length + end.Length)..];
    }

    if (!text.StartsWith("<"u8))
      return false;

    text = text[1..];
    var stop = text.IndexOfAny(" \t\r\n>"u8);
    if (stop < 0)
      return false;

    var name = Encoding.Latin1.GetString(text[..Math.Min(stop, 100)]);
    if (!_products.Contains(name[(name.IndexOf(':') + 1)..]))
      return false;

    var close = text.IndexOf((byte)'>');
    return (close < 0 ? text : text[..close]).IndexOf("http://pds.nasa.gov/pds4/pds/v"u8) >= 0;
  }

  /// <summary>Reads a label. What precedes the declaration is left out: some labels open with a comment, which XML does not allow.</summary>
  public static XDocument Parse(ReadOnlySpan<byte> text) {
    if (!IsStart(text))
      throw new InvalidDataException("This is no PDS4 label of an image: it does not open with an observational, browse, thumbnail or ancillary product in the PDS4 namespace.");

    var start = text.IndexOf("<?xml "u8);
    if (start > 0 && start < text.IndexOf("<Product_"u8))
      text = text[start..];

    var bytes = text.ToArray();
    try {
      using (var reader = _Open(bytes))
        while (reader.Read())
          if (reader.Depth > _DEEPEST)
            throw new InvalidDataException($"The PDS4 label nests its elements deeper than {_DEEPEST} levels.");

      using var again = _Open(bytes);
      return XDocument.Load(again);
    } catch (XmlException e) {
      throw new InvalidDataException("The PDS4 label is broken: " + e.Message, e);
    }
  }

  private static XmlReader _Open(byte[] text)
    => XmlReader.Create(new MemoryStream(text), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true });

  /// <summary>All children of a name.</summary>
  public static IEnumerable<XElement> All(this XElement? parent, string name) => parent?.Elements().Where(e => e.Name.LocalName == name) ?? [];

  /// <summary>The first element down a path of names, or <c>null</c>.</summary>
  public static XElement? At(this XElement? parent, params string[] path) {
    foreach (var name in path)
      parent = parent.All(name).FirstOrDefault();

    return parent;
  }

  /// <summary>The text of the first element down a path of names, or <c>null</c> where there is none or it is empty.</summary>
  public static string? TextAt(this XElement? parent, params string[] path) => parent.At(path)?.Value.Trim() is { Length: > 0 } text ? text : null;

  /// <summary>Whether two names are the same to a label.</summary>
  public static bool IsSame(this string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

  /// <summary>What an array is called by the part of the label that says how to show it.</summary>
  public static string? ReferenceOf(XElement settings) => settings.TextAt("Local_Internal_Reference", "local_identifier_reference");

  /// <summary>The parts of the label that say how arrays are to be shown.</summary>
  public static IEnumerable<XElement> DisplaySettings(XElement product)
    => product.Elements().Where(static e => e.Name.LocalName is "Observation_Area" or "Context_Area").SelectMany(static a => a.All("Discipline_Area")).SelectMany(static d => d.All("Display_Settings"));

  /// <summary>The part of the label that describes the map.</summary>
  public static XElement? Cartography(XElement product)
    => product.Elements().Where(static e => e.Name.LocalName is "Observation_Area" or "Context_Area").Select(static a => a.At("Discipline_Area", "Cartography")).FirstOrDefault(static c => c != null);
}

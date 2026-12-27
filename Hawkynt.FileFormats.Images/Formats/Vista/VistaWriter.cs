using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Vista;

/// <summary>Writes Vista data files as <c>VWriteFile</c> does, and Vista plain files.</summary>
public static class VistaWriter {

  public static byte[] ToBytes(VistaFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.IsPlain ? _Plain(file) : _Vfile(file);
  }

  private static byte[] _Vfile(VistaFile file) {
    var text = new StringBuilder("V-data 2 ");
    var blocks = new List<byte[]>();
    long offset = 0;
    _List(text, file.Attributes, 1, blocks, ref offset);
    text.Append("\n\f\n");

    using var stream = new MemoryStream();
    stream.Write(_Latin1(text.ToString()));
    foreach (var block in blocks)
      stream.Write(block);

    return stream.ToArray();
  }

  private static void _List(StringBuilder text, IReadOnlyList<VistaAttribute> attributes, int indent, List<byte[]> blocks, ref long offset) {
    text.Append("{\n");
    foreach (var attribute in attributes)
      _Attribute(text, attribute, indent, blocks, ref offset);

    text.Append('\t', indent - 1).Append('}');
  }

  private static void _Attribute(StringBuilder text, VistaAttribute attribute, int indent, List<byte[]> blocks, ref long offset) {
    var name = attribute.Name;
    if (name.Length == 0 || name.Length > 256 || name.Any(static c => c is '}' or ':' or ' ' or '\t' or '\n' || char.IsWhiteSpace(c)) || name[0] == '{')
      throw new ArgumentException($"\"{name}\" cannot be a Vista attribute name.");

    text.Append('\t', indent).Append(name).Append(": ");
    switch (attribute.Value) {
      case VistaText(var value):
        _String(text, value);
        break;

      case VistaList(var children):
        _List(text, children, indent + 1, blocks, ref offset);
        break;

      case VistaObject(var type, var children, var data):
        if (type.Length == 0)
          throw new ArgumentException($"Vista object {name} has no type.");

        if (children.Any(static c => c.Name is "data" or "length"))
          throw new ArgumentException($"Vista object {name} names data or length itself; the writer places them.");

        if (type == "image")
          try {
            VistaImage.Of((VistaObject)attribute.Value);
          } catch (InvalidDataException error) {
            throw new ArgumentException(error.Message, error);
          }

        _String(text, type);
        text.Append(' ');
        var list = children;
        if (data.Length > 0) {
          list = [
            new("data", new VistaText(offset.ToString(CultureInfo.InvariantCulture))),
            new("length", new VistaText(data.Length.ToString(CultureInfo.InvariantCulture))),
            .. children,
          ];
          offset += data.Length;
          blocks.Add(data);
        }

        _List(text, list, indent + 1, blocks, ref offset);
        break;

      default:
        throw new ArgumentException($"Vista attribute {name} has no value.");
    }

    text.Append('\n');
  }

  /// <summary>Vista's <c>WriteString</c>: quoted where anything but letters, digits, <c>.</c>, <c>-</c>, <c>+</c> and <c>_</c> is in it.</summary>
  private static void _String(StringBuilder text, string value) {
    if (value.Length > 0 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+' or '_')) {
      text.Append(value);
      return;
    }

    text.Append('"');
    foreach (var c in value)
      _ = c switch {
        '\n' => text.Append("\\n\\\n"),
        '"' => text.Append("\\\""),
        _ => text.Append(c),
      };

    text.Append('"');
  }

  private static byte[] _Plain(VistaFile file) {
    var images = file.Images;
    if (images.Count != 1 || file.Attributes.Count != 1)
      throw new ArgumentException("A Vista plain file holds one image and nothing else.");

    var image = images[0];
    var text = new StringBuilder();
    text.Append(VistaRepresentations.Name(image.Representation)).Append(' ')
      .Append(image.Bands.ToString(CultureInfo.InvariantCulture)).Append(' ')
      .Append(image.Rows.ToString(CultureInfo.InvariantCulture)).Append(' ')
      .Append(image.Columns.ToString(CultureInfo.InvariantCulture)).Append('\n');
    for (var band = 0; band < image.Bands; ++band)
      for (var row = 0; row < image.Rows; ++row) {
        for (var column = 0; column < image.Columns; ++column) {
          if (column > 0)
            text.Append(' ');

          var value = image.Value(band, row, column);
          text.Append(image.Representation == VistaRepresentation.Float ? ((float)value).ToString("R", CultureInfo.InvariantCulture) : value.ToString("R", CultureInfo.InvariantCulture));
        }

        text.Append('\n');
      }

    return _Latin1(text.ToString());
  }

  private static byte[] _Latin1(string text) {
    if (text.Any(static c => c > 0xFF))
      throw new ArgumentException("Vista files are 8-bit text.");

    return Encoding.Latin1.GetBytes(text);
  }
}

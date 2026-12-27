using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.ScientificVolume;

namespace FileFormat.VtkImage;

/// <summary>Writes VTK image data as the file's <see cref="VtkImageFile.Encoding"/> says.</summary>
/// <remarks>
/// Legacy files are written as <c>vtkStructuredPointsWriter</c> lays them out (version 3.0, big-endian binary or
/// ASCII), the active point array as <c>SCALARS</c> or <c>COLOR_SCALARS</c> and every other array in a
/// <c>FIELD</c>. XML files are written as <c>vtkXMLImageDataWriter</c> does, with 32-bit headers, little-endian,
/// uncompressed or compressed with zlib in blocks of 32 KiB.
/// </remarks>
public static class VtkImageWriter {

  /// <summary>The size of a compressed block, as <c>vtkXMLWriter</c> uses it.</summary>
  private const int _BLOCK = 32768;

  public static byte[] ToBytes(VtkImageFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _Check(file);
    return file.Encoding is VtkEncoding.LegacyBinary or VtkEncoding.LegacyAscii ? _Legacy(file) : _Xml(file);
  }

  private static void _Check(VtkImageFile file) {
    if (file.Width < 1 || file.Height < 1 || file.Depth < 1)
      throw new ArgumentException($"A VTK image of {file.Width} × {file.Height} × {file.Depth} points has no points.", nameof(file));
    if (file.Spacing.Length != 3 || file.Origin.Length != 3 || file.ExtentStart.Length != 3)
      throw new ArgumentException("Spacing, Origin and ExtentStart have three numbers each.", nameof(file));
    if (file.Direction is { Length: not 9 })
      throw new ArgumentException("Direction has nine numbers.", nameof(file));
    if (!Enum.IsDefined(file.Encoding) || !Enum.IsDefined(file.Compressor))
      throw new ArgumentException("The encoding or the compressor is unknown.", nameof(file));
    if (file.Compressor is not (VtkCompressor.None or VtkCompressor.ZLib))
      throw new ArgumentException($"Arrays are written uncompressed or with zlib, not with {file.Compressor}.", nameof(file));
    if (file.Encoding is VtkEncoding.LegacyBinary or VtkEncoding.LegacyAscii && file.Compressor != VtkCompressor.None)
      throw new ArgumentException("Legacy files are not compressed.", nameof(file));
    if (file.Title.Contains('\n') || file.Title.Contains('\r'))
      throw new ArgumentException("The title is one line.", nameof(file));

    var cells = (long)Math.Max(1, file.Width - 1) * Math.Max(1, file.Height - 1) * Math.Max(1, file.Depth - 1);
    foreach (var (arrays, count) in new[] { (file.PointArrays, file.PointCount), (file.CellArrays, cells) })
      foreach (var array in arrays) {
        if (array.Name.Length == 0 || array.Name.Any(static c => c < ' ' || c > '~'))
          throw new ArgumentException($"The array name \"{array.Name}\" is empty or not printable ASCII.", nameof(file));
        if (array.Components < 1 || !Enum.IsDefined(array.Type) || VolumeSamples.IsComplex(array.Type))
          throw new ArgumentException($"The array \"{array.Name}\" has no type VTK stores.", nameof(file));
        if (array.Data.Length != VolumeSamples.BytesFor(array.Type, count * array.Components))
          throw new ArgumentException($"The array \"{array.Name}\" holds {array.Data.Length} bytes, not the {VolumeSamples.BytesFor(array.Type, count * array.Components)} its points want.", nameof(file));
        if (array.Type == VolumeSampleType.Bit && file.Encoding is not (VtkEncoding.LegacyBinary or VtkEncoding.LegacyAscii))
          throw new ArgumentException($"The bit array \"{array.Name}\" has no type in an XML file.", nameof(file));
      }

    foreach (var arrays in new[] { file.PointArrays, file.CellArrays })
      if (arrays.Select(static a => a.Name).Distinct().Count() != arrays.Count)
        throw new ArgumentException("Two arrays share a name.", nameof(file));
  }

  private static string _Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

  private static string _Numbers(IEnumerable<double> values) => string.Join(" ", values.Select(_Number));

  // ---------------------------------------------------------------------------------------------
  // Legacy

  private static byte[] _Legacy(VtkImageFile file) {
    var isBinary = file.Encoding == VtkEncoding.LegacyBinary;
    using var output = new MemoryStream();
    void Text(string text) => output.Write(Encoding.ASCII.GetBytes(text));

    Text("# vtk DataFile Version 3.0\n");
    Text((file.Title.Length == 0 ? "vtk output" : file.Title) + "\n");
    Text(isBinary ? "BINARY\n" : "ASCII\n");
    Text("DATASET STRUCTURED_POINTS\n");
    if (file.ExtentStart.Any(static e => e != 0))
      Text($"EXTENT {file.ExtentStart[0]} {file.ExtentStart[0] + file.Width - 1} {file.ExtentStart[1]} {file.ExtentStart[1] + file.Height - 1} {file.ExtentStart[2]} {file.ExtentStart[2] + file.Depth - 1}\n");
    else
      Text($"DIMENSIONS {file.Width} {file.Height} {file.Depth}\n");
    Text($"SPACING {_Numbers(file.Spacing)}\n");
    Text($"ORIGIN {_Numbers(file.Origin)}\n");

    if (file.CellArrays.Count > 0) {
      Text($"CELL_DATA {(long)Math.Max(1, file.Width - 1) * Math.Max(1, file.Height - 1) * Math.Max(1, file.Depth - 1)}\n");
      _LegacyArrays(file.CellArrays, null, (long)Math.Max(1, file.Width - 1) * Math.Max(1, file.Height - 1) * Math.Max(1, file.Depth - 1), isBinary, output, Text);
    }

    if (file.PointArrays.Count > 0) {
      Text($"POINT_DATA {file.PointCount}\n");
      _LegacyArrays(file.PointArrays, file.ActiveArray, file.PointCount, isBinary, output, Text);
    }

    return output.ToArray();
  }

  private static void _LegacyArrays(IReadOnlyList<VtkDataArray> arrays, VtkDataArray? active, long tuples, bool isBinary, MemoryStream output, Action<string> text) {
    var main = active ?? arrays.FirstOrDefault(static a => a.Kind is VtkArrayKind.Scalars or VtkArrayKind.ColorScalars);
    if (main != null) {
      var isColour = main.Kind == VtkArrayKind.ColorScalars && main.Type == VolumeSampleType.UInt8;
      if (isColour) {
        text($"COLOR_SCALARS {_Encode(main.Name)} {main.Components}\n");
        if (isBinary)
          output.Write(main.Data);
        else
          _Ascii(main.Data.Select(static b => (double)b / 255.0), main.Components, text, static v => v.ToString("0.######", CultureInfo.InvariantCulture));
        text("\n");
      } else {
        text($"SCALARS {_Encode(main.Name)} {VtkTypes.ToLegacy(main.Type)} {main.Components}\nLOOKUP_TABLE {main.LookupTable}\n");
        _LegacyData(main, tuples, isBinary, output, text);
      }
    }

    var rest = arrays.Where(a => !ReferenceEquals(a, main)).ToList();
    if (rest.Count == 0)
      return;

    text($"FIELD FieldData {rest.Count}\n");
    foreach (var array in rest) {
      text($"{_Encode(array.Name)} {array.Components} {tuples} {VtkTypes.ToLegacy(array.Type)}\n");
      _LegacyData(array, tuples, isBinary, output, text);
    }
  }

  /// <remarks>A bit array's last byte may hold more bits than there are tuples; only the tuples are written as text.</remarks>
  private static void _LegacyData(VtkDataArray array, long tuples, bool isBinary, MemoryStream output, Action<string> text) {
    if (isBinary) {
      var data = array.Data.ToArray();
      if (array.Type != VolumeSampleType.Bit)
        VolumeSamples.Swap(data, array.Type);
      output.Write(data);
    } else {
      var count = tuples * array.Components;
      _Ascii(Enumerable.Range(0, checked((int)count)).Select(i => VolumeSamples.Read(array.Data, i, array.Type, false, true)), array.Components, text, _Number);
    }

    text("\n");
  }

  private static void _Ascii(IEnumerable<double> values, int components, Action<string> text, Func<double, string> format) {
    var line = new StringBuilder();
    var onLine = 0;
    foreach (var value in values) {
      line.Append(format(value)).Append(' ');
      if (++onLine == Math.Max(9, components)) {
        text(line.ToString().TrimEnd() + "\n");
        line.Clear();
        onLine = 0;
      }
    }

    if (line.Length > 0)
      text(line.ToString().TrimEnd() + "\n");
  }

  /// <summary>Escapes what a legacy name cannot hold, as <c>vtkDataWriter::EncodeString</c> does: blanks, <c>%</c> and anything not printable.</summary>
  private static string _Encode(string name) {
    var result = new StringBuilder();
    foreach (var c in name)
      if (c is <= ' ' or > '~' or '%' or '"')
        result.Append('%').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
      else
        result.Append(c);

    return result.ToString();
  }

  // ---------------------------------------------------------------------------------------------
  // XML

  private static byte[] _Xml(VtkImageFile file) {
    var isAppended = file.Encoding is VtkEncoding.XmlAppendedRaw or VtkEncoding.XmlAppendedBase64;
    var isBase64 = file.Encoding is VtkEncoding.XmlAppendedBase64 or VtkEncoding.XmlBinary;
    var appended = new MemoryStream();
    var xml = new StringBuilder();
    var extent = $"{file.ExtentStart[0]} {file.ExtentStart[0] + file.Width - 1} {file.ExtentStart[1]} {file.ExtentStart[1] + file.Height - 1} {file.ExtentStart[2]} {file.ExtentStart[2] + file.Depth - 1}";

    xml.Append("<?xml version=\"1.0\"?>\n");
    xml.Append("<VTKFile type=\"ImageData\" version=\"1.0\" byte_order=\"LittleEndian\" header_type=\"UInt32\"");
    if (file.Compressor == VtkCompressor.ZLib)
      xml.Append(" compressor=\"vtkZLibDataCompressor\"");
    xml.Append(">\n");
    xml.Append($"  <ImageData WholeExtent=\"{extent}\" Origin=\"{_Numbers(file.Origin)}\" Spacing=\"{_Numbers(file.Spacing)}\" Direction=\"{_Numbers(file.Direction ?? [1, 0, 0, 0, 1, 0, 0, 0, 1])}\">\n");
    xml.Append($"    <Piece Extent=\"{extent}\">\n");
    var active = file.ActiveArray;
    xml.Append(active == null ? "      <PointData>\n" : $"      <PointData Scalars=\"{_Attribute(active.Name)}\">\n");
    foreach (var array in file.PointArrays)
      _XmlArray(array, file, isAppended, isBase64, appended, xml);
    xml.Append("      </PointData>\n      <CellData>\n");
    foreach (var array in file.CellArrays)
      _XmlArray(array, file, isAppended, isBase64, appended, xml);
    xml.Append("      </CellData>\n    </Piece>\n  </ImageData>\n");

    using var output = new MemoryStream();
    if (isAppended) {
      xml.Append($"  <AppendedData encoding=\"{(isBase64 ? "base64" : "raw")}\">\n   _");
      output.Write(Encoding.UTF8.GetBytes(xml.ToString()));
      output.Write(appended.ToArray());
      output.Write("\n  </AppendedData>\n</VTKFile>\n"u8);
    } else {
      xml.Append("</VTKFile>\n");
      output.Write(Encoding.UTF8.GetBytes(xml.ToString()));
    }

    return output.ToArray();
  }

  private static string _Attribute(string text) => text.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

  private static void _XmlArray(VtkDataArray array, VtkImageFile file, bool isAppended, bool isBase64, MemoryStream appended, StringBuilder xml) {
    var format = isAppended ? "appended" : isBase64 ? "binary" : "ascii";
    xml.Append($"        <DataArray type=\"{VtkTypes.ToXml(array.Type)}\" Name=\"{_Attribute(array.Name)}\"");
    if (array.Components != 1)
      xml.Append($" NumberOfComponents=\"{array.Components}\"");
    xml.Append($" format=\"{format}\"");

    if (format == "ascii") {
      xml.Append(">\n          ");
      var count = array.TupleCount * array.Components;
      xml.Append(string.Join(" ", Enumerable.Range(0, checked((int)count)).Select(i => _Number(VolumeSamples.Read(array.Data, i, array.Type, false)))));
      xml.Append("\n        </DataArray>\n");
      return;
    }

    var (header, body) = _Binary(array.Data, file.Compressor);
    var encoded = isBase64
      ? file.Compressor == VtkCompressor.None
        ? Encoding.ASCII.GetBytes(Convert.ToBase64String([.. header, .. body]))
        : Encoding.ASCII.GetBytes(Convert.ToBase64String(header) + Convert.ToBase64String(body))
      : [.. header, .. body];

    if (isAppended) {
      xml.Append($" offset=\"{appended.Length}\"/>\n");
      appended.Write(encoded);
    } else
      xml.Append(">\n          ").Append(Encoding.ASCII.GetString(encoded)).Append("\n        </DataArray>\n");
  }

  /// <summary>The header of 32-bit words and the bytes after it.</summary>
  private static (byte[] Header, byte[] Body) _Binary(byte[] data, VtkCompressor compressor) {
    if (compressor == VtkCompressor.None) {
      var count = new byte[4];
      BinaryPrimitives.WriteUInt32LittleEndian(count, checked((uint)data.Length));
      return (count, data);
    }

    var blocks = (data.Length + _BLOCK - 1) / _BLOCK;
    var header = new byte[(3 + blocks) * 4];
    BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)blocks);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), _BLOCK);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)(data.Length % _BLOCK));
    using var body = new MemoryStream();
    for (var i = 0; i < blocks; ++i) {
      var start = i * _BLOCK;
      using var packed = new MemoryStream();
      using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, true))
        zlib.Write(data, start, Math.Min(_BLOCK, data.Length - start));
      BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12 + i * 4), (uint)packed.Length);
      body.Write(packed.ToArray());
    }

    return (header, body.ToArray());
  }
}

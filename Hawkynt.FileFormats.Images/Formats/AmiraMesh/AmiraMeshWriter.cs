using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileFormat.AmiraMesh;

/// <summary>Writes an <see cref="AmiraMeshFile"/> as an AmiraMesh 2.1 uniform lattice.</summary>
public static class AmiraMeshWriter {

  public static byte[] ToBytes(AmiraMeshFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width < 1 || file.Height < 1 || file.Depth < 1)
      throw new ArgumentException($"AmiraMesh lattice must be at least 1x1x1; got {file.Width}x{file.Height}x{file.Depth}.", nameof(file));

    if (file.Components < 1)
      throw new ArgumentException("AmiraMesh lattice needs at least one component per voxel.", nameof(file));

    var size = AmiraMeshFile.SizeOf(file.DataType);
    var expected = checked((long)file.Width * file.Height * file.Depth * file.Components * size);
    if (file.PixelData.LongLength != expected)
      throw new ArgumentException($"AmiraMesh lattice needs {expected} sample bytes; got {file.PixelData.Length}.", nameof(file));

    if (file.Encoding == AmiraMeshEncoding.Ascii && file.Compression != AmiraMeshCompression.None)
      throw new ArgumentException("AmiraMesh ASCII files cannot carry compressed sections.", nameof(file));

    if (file.Compression == AmiraMeshCompression.HxByteRle && size != 1)
      throw new ArgumentException("HxByteRLE is written for byte lattices only; ahds and Bio-Formats decode it as bytes per voxel.", nameof(file));

    var sliceBytes = (int)(expected / file.Depth);
    var body = file.Encoding switch {
      AmiraMeshEncoding.Ascii => _Ascii(file, size),
      _ => _Compress(file.Compression, _Binary(file, size), sliceBytes),
    };

    var header = _Header(file, body.Length);
    using var output = new MemoryStream(header.Length + body.Length + 1);
    output.Write(header);
    output.Write(body);
    output.WriteByte((byte)'\n');
    return output.ToArray();
  }

  private static byte[] _Header(AmiraMeshFile file, int bodyLength) {
    var type = AmiraMeshFile.NameOf(file.DataType);
    var format = file.Encoding switch {
      AmiraMeshEncoding.BinaryLittleEndian => "BINARY-LITTLE-ENDIAN",
      AmiraMeshEncoding.BinaryBigEndian => "BINARY",
      _ => "ASCII",
    };

    var builder = new StringBuilder();
    builder.Append("# AmiraMesh ").Append(format).Append(" 2.1\n\n\n");
    builder.Append(CultureInfo.InvariantCulture, $"define Lattice {file.Width} {file.Height} {file.Depth}\n\n");
    builder.Append("Parameters {\n");
    if (file.Materials.Count > 0) {
      builder.Append("    Materials {\n");
      foreach (var material in file.Materials) {
        builder.Append("        ").Append(_Word(material.Name, "Material")).Append(" {\n");
        builder.Append(CultureInfo.InvariantCulture, $"            Id {material.Id}");
        if (material.HasColor)
          builder.Append(CultureInfo.InvariantCulture, $",\n            Color {_Real(material.Red!.Value)} {_Real(material.Green!.Value)} {_Real(material.Blue!.Value)}");

        builder.Append("\n        }\n");
      }

      builder.Append("    }\n");
    }

    var components = file.Components > 1 ? $"[{file.Components}]" : "";
    builder.Append(CultureInfo.InvariantCulture, $"    Content \"{file.Width}x{file.Height}x{file.Depth} {type}{components}, uniform coordinates\",\n");
    var box = file.BoundingBox is { Length: 6 } given
      ? given
      : [0, file.Width - 1, 0, file.Height - 1, 0, file.Depth - 1];
    builder.Append("    BoundingBox");
    foreach (var value in box)
      builder.Append(' ').Append(value.ToString("R", CultureInfo.InvariantCulture));

    builder.Append(",\n    CoordType \"uniform\"\n}\n\n");
    builder.Append("Lattice { ").Append(type).Append(components).Append(' ').Append(_Word(file.FieldName, "Data")).Append(" } @1");
    switch (file.Compression) {
      case AmiraMeshCompression.HxByteRle: builder.Append(CultureInfo.InvariantCulture, $"(HxByteRLE,{bodyLength})"); break;
      case AmiraMeshCompression.HxZip: builder.Append(CultureInfo.InvariantCulture, $"(HxZip,{bodyLength})"); break;
    }

    builder.Append("\n\n# Data section follows\n@1\n");
    return Encoding.ASCII.GetBytes(builder.ToString());
  }

  /// <summary>A header identifier: names in the header are bare words, so anything else becomes an underscore.</summary>
  private static string _Word(string name, string fallback) {
    if (string.IsNullOrEmpty(name))
      return fallback;

    var chars = name.ToCharArray();
    for (var i = 0; i < chars.Length; ++i)
      if (!(char.IsAsciiLetterOrDigit(chars[i]) || chars[i] is '_' or '-'))
        chars[i] = '_';

    return char.IsAsciiLetter(chars[0]) || chars[0] == '_' ? new(chars) : "_" + new string(chars);
  }

  private static string _Real(float value) => value.ToString("R", CultureInfo.InvariantCulture);

  private static byte[] _Binary(AmiraMeshFile file, int size) {
    if (file.Encoding != AmiraMeshEncoding.BinaryBigEndian || size == 1)
      return file.PixelData;

    var swapped = (byte[])file.PixelData.Clone();
    for (var i = 0; i < swapped.Length; i += size)
      swapped.AsSpan(i, size).Reverse();

    return swapped;
  }

  private static byte[] _Compress(AmiraMeshCompression compression, byte[] data, int sliceBytes) {
    switch (compression) {
      case AmiraMeshCompression.HxByteRle: {
        // Each slice is encoded on its own: Bio-Formats refuses a run that crosses a slice boundary.
        using var output = new MemoryStream();
        for (var offset = 0; offset < data.Length; offset += sliceBytes)
          output.Write(AmiraMeshByteRle.Encode(data.AsSpan(offset, sliceBytes)));

        return output.ToArray();
      }
      case AmiraMeshCompression.HxZip: {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, true))
          zlib.Write(data);

        return output.ToArray();
      }
      default:
        return data;
    }
  }

  /// <summary>One voxel per line, its components separated by spaces, numbers in the shortest form that reads back exactly.</summary>
  private static byte[] _Ascii(AmiraMeshFile file, int size) {
    var builder = new StringBuilder(file.PixelData.Length * 3);
    var samples = file.PixelData.AsSpan();
    var component = 0;
    for (var offset = 0; offset < samples.Length; offset += size) {
      var sample = samples.Slice(offset, size);
      var text = file.DataType switch {
        AmiraMeshDataType.Byte => sample[0].ToString(CultureInfo.InvariantCulture),
        AmiraMeshDataType.Short => BinaryPrimitives.ReadInt16LittleEndian(sample).ToString(CultureInfo.InvariantCulture),
        AmiraMeshDataType.UShort => BinaryPrimitives.ReadUInt16LittleEndian(sample).ToString(CultureInfo.InvariantCulture),
        AmiraMeshDataType.Int => BinaryPrimitives.ReadInt32LittleEndian(sample).ToString(CultureInfo.InvariantCulture),
        AmiraMeshDataType.UInt => BinaryPrimitives.ReadUInt32LittleEndian(sample).ToString(CultureInfo.InvariantCulture),
        AmiraMeshDataType.Float => BinaryPrimitives.ReadSingleLittleEndian(sample).ToString("R", CultureInfo.InvariantCulture),
        _ => BinaryPrimitives.ReadDoubleLittleEndian(sample).ToString("R", CultureInfo.InvariantCulture),
      };

      builder.Append(text);
      builder.Append(++component == file.Components ? '\n' : ' ');
      if (component == file.Components)
        component = 0;
    }

    // The last newline is written by ToBytes after every section.
    if (builder.Length > 0)
      builder.Length--;

    return Encoding.ASCII.GetBytes(builder.ToString());
  }
}

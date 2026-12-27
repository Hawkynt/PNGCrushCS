using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace FileFormat.Vista;

/// <summary>An <c>image</c> object of a Vista file, its sizes taken from its attributes as <c>VImageDecodeMethod</c> does.</summary>
public sealed class VistaImage {

  /// <summary>The object the image was read from.</summary>
  public VistaObject Object { get; }

  public int Bands { get; }
  public int Rows { get; }
  public int Columns { get; }
  public int Frames { get; }
  public int Viewpoints { get; }
  public int Colors { get; }
  public int Components { get; }
  public VistaRepresentation Representation { get; }

  /// <summary>Whether the three bands are red, green and blue.</summary>
  public bool IsRgb => this.Bands == 3 && this.Colors == 3 && this.Object["color_interp"] == "rgb";

  private VistaImage(VistaObject image, int bands, int rows, int columns, int frames, int viewpoints, int colors, int components, VistaRepresentation repn) {
    this.Object = image;
    (this.Bands, this.Rows, this.Columns, this.Frames, this.Viewpoints, this.Colors, this.Components, this.Representation) = (bands, rows, columns, frames, viewpoints, colors, components, repn);
  }

  /// <summary>Reads the sizes of an image object; <paramref name="checkData"/> also holds its data to them.</summary>
  public static VistaImage Of(VistaObject image, bool checkData = true) {
    ArgumentNullException.ThrowIfNull(image);
    int Number(string name, bool required) {
      var text = image[name];
      if (text == null)
        return required ? throw new InvalidDataException($"Vista image has no {name}.") : 1;

      if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) || value < 1)
        throw new InvalidDataException($"Vista image {name} \"{text}\" is not a whole number above zero.");

      return value;
    }

    var repnName = image["repn"] ?? throw new InvalidDataException("Vista image has no repn.");
    var repn = VistaRepresentations.Parse(repnName) ?? throw new InvalidDataException($"Vista image repn \"{repnName}\" is not one of bit, ubyte, sbyte, short, long, float, double.");
    var (bands, rows, columns) = (Number("nbands", false), Number("nrows", true), Number("ncolumns", true));
    var (frames, viewpoints, colors, components) = (Number("nframes", false), Number("nviewpoints", false), Number("ncolors", false), Number("ncomponents", false));
    if ((long)frames * viewpoints * colors * components != bands) {
      // Older files set only nbands.
      if (bands != 1 && frames == 1 && viewpoints == 1 && colors == 1 && components == 1)
        components = bands;
      else
        throw new InvalidDataException("Vista image has inconsistent nbands.");
    }

    var expected = VistaRepresentations.Length(repn, (long)bands * rows * columns);
    if (expected > int.MaxValue)
      throw new InvalidDataException($"Vista image of {bands}x{rows}x{columns} is more than can be held.");

    if (checkData && image.Data.Length != expected)
      throw new InvalidDataException($"Vista image of {bands}x{rows}x{columns} {repnName} needs {expected} bytes and has {image.Data.Length}.");

    return new(image, bands, rows, columns, frames, viewpoints, colors, components, repn);
  }

  /// <summary>The number of one sample.</summary>
  public double Value(int band, int row, int column) {
    var index = ((long)band * this.Rows + row) * this.Columns + column;
    var data = this.Object.Data;
    return this.Representation switch {
      VistaRepresentation.Bit => (data[index >> 3] >> (7 - (int)(index & 7))) & 1,
      VistaRepresentation.UByte => data[index],
      VistaRepresentation.SByte => (sbyte)data[index],
      VistaRepresentation.Short => BinaryPrimitives.ReadInt16BigEndian(data.AsSpan((int)(index * 2))),
      VistaRepresentation.Long => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan((int)(index * 4))),
      VistaRepresentation.Float => BinaryPrimitives.ReadSingleBigEndian(data.AsSpan((int)(index * 4))),
      _ => BinaryPrimitives.ReadDoubleBigEndian(data.AsSpan((int)(index * 8))),
    };
  }

  /// <summary>Every sample's number, band after band, row after row.</summary>
  public IEnumerable<double> Values() {
    for (var band = 0; band < this.Bands; ++band)
      for (var row = 0; row < this.Rows; ++row)
        for (var column = 0; column < this.Columns; ++column)
          yield return this.Value(band, row, column);
  }

  /// <summary>Packs numbers into an image object's data: big-endian, bits most significant first.</summary>
  public static byte[] Pack(VistaRepresentation repn, IReadOnlyList<double> values) {
    var data = new byte[VistaRepresentations.Length(repn, values.Count)];
    for (var i = 0; i < values.Count; ++i) {
      var value = values[i];
      switch (repn) {
        case VistaRepresentation.Bit:
          if (value != 0)
            data[i >> 3] |= (byte)(0x80 >> (i & 7));
          break;
        case VistaRepresentation.UByte:
          data[i] = (byte)value;
          break;
        case VistaRepresentation.SByte:
          data[i] = (byte)(sbyte)value;
          break;
        case VistaRepresentation.Short:
          BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(i * 2), (short)value);
          break;
        case VistaRepresentation.Long:
          BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(i * 4), (int)value);
          break;
        case VistaRepresentation.Float:
          BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(i * 4), (float)value);
          break;
        default:
          BinaryPrimitives.WriteDoubleBigEndian(data.AsSpan(i * 8), value);
          break;
      }
    }

    return data;
  }

  /// <summary>An image object's attributes in the order Vista's encoder puts them, the optional sizes only where they are not 1.</summary>
  public static List<VistaAttribute> Attributes(int bands, int rows, int columns, VistaRepresentation repn, int frames = 1, int viewpoints = 1, int colors = 1, int components = 1) {
    var list = new List<VistaAttribute>();
    void Add(string name, int value, bool always) {
      if (always || value != 1)
        list.Add(new(name, new VistaText(value.ToString(CultureInfo.InvariantCulture))));
    }

    Add("nbands", bands, false);
    Add("nframes", frames, false);
    Add("nviewpoints", viewpoints, false);
    Add("ncolors", colors, false);
    Add("ncomponents", components, false);
    Add("nrows", rows, true);
    Add("ncolumns", columns, true);
    list.Add(new("repn", new VistaText(VistaRepresentations.Name(repn))));
    return list;
  }
}

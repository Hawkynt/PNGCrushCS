using System;
using FileFormat.ScientificVolume;

namespace FileFormat.VtkImage;

/// <summary>What a legacy file calls an array of point or cell data; the XML files have no such names.</summary>
public enum VtkArrayKind {
  Scalars,
  /// <summary>Colours: bytes in a binary file, fractions from 0 to 1 in an ASCII one.</summary>
  ColorScalars,
  Vectors,
  Normals,
  TextureCoordinates,
  Tensors,
  /// <summary>An array of a <c>FIELD</c> block, or any array of an XML file but the active scalars.</summary>
  Field,
  GlobalIds,
  PedigreeIds,
}

/// <summary>One array of numbers over the points (or cells) of an image: a tuple of <see cref="Components"/> numbers each, x fastest.</summary>
/// <param name="Name">The array's name.</param>
/// <param name="Type">What the numbers are stored as; a bit array packs eight to a byte, the first in the most significant bit.</param>
/// <param name="Components">How many numbers a tuple has.</param>
/// <param name="Data">The numbers, little-endian, tuple after tuple.</param>
/// <param name="Kind">What the legacy file calls the array.</param>
/// <param name="LookupTable">The lookup table a legacy <c>SCALARS</c> array names; <c>default</c> where it names none.</param>
public sealed record VtkDataArray(string Name, VolumeSampleType Type, int Components, byte[] Data, VtkArrayKind Kind = VtkArrayKind.Scalars, string LookupTable = "default") {

  /// <summary>How many tuples the data holds.</summary>
  public long TupleCount => this.Type == VolumeSampleType.Bit ? this.Data.Length * 8L / this.Components : this.Data.Length / ((long)VolumeSamples.BytesPer(this.Type) * this.Components);

  /// <summary>A number of the array.</summary>
  public double this[long tuple, int component = 0] => VolumeSamples.Read(this.Data, tuple * this.Components + component, this.Type, false, true);

  /// <summary>Whether the array holds RGB or RGBA colours: bytes, three or four of them a point.</summary>
  /// <remarks>VTK writes every array of bytes as <c>COLOR_SCALARS</c>; one or two components a point are grey.</remarks>
  public bool IsColour => this.Type == VolumeSampleType.UInt8 && this.Components is 3 or 4;
}

/// <summary>A lookup table of a legacy file: RGBA colours, each part from 0 to 1.</summary>
/// <param name="Name">What <c>SCALARS</c> arrays call it.</param>
/// <param name="Colors">Four numbers a colour.</param>
public sealed record VtkLookupTable(string Name, double[] Colors);

/// <summary>How a file stores its arrays.</summary>
public enum VtkEncoding {
  /// <summary>Legacy <c>.vtk</c>, big-endian binary.</summary>
  LegacyBinary,
  /// <summary>Legacy <c>.vtk</c>, numbers as text.</summary>
  LegacyAscii,
  /// <summary>XML <c>.vti</c>, the bytes in the <c>AppendedData</c> section as they are.</summary>
  XmlAppendedRaw,
  /// <summary>XML <c>.vti</c>, the bytes in the <c>AppendedData</c> section in base64.</summary>
  XmlAppendedBase64,
  /// <summary>XML <c>.vti</c>, every array in its own element in base64.</summary>
  XmlBinary,
  /// <summary>XML <c>.vti</c>, every array in its own element as text.</summary>
  XmlAscii,
}

/// <summary>How the arrays of an XML file are compressed, block by block.</summary>
public enum VtkCompressor {
  None,
  /// <summary><c>vtkZLibDataCompressor</c>: a zlib stream a block.</summary>
  ZLib,
  /// <summary><c>vtkLZ4DataCompressor</c>: a raw LZ4 block a block.</summary>
  Lz4,
  /// <summary><c>vtkLZMADataCompressor</c>: an xz stream a block.</summary>
  Lzma,
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace FileFormat.Vista;

/// <summary>The value of a Vista attribute: a string, a nested list, or an object of some type.</summary>
public abstract record VistaValue;

/// <summary>A string value; numbers are strings too.</summary>
public sealed record VistaText(string Text) : VistaValue;

/// <summary>A nested attribute list.</summary>
public sealed record VistaList(IReadOnlyList<VistaAttribute> Attributes) : VistaValue;

/// <summary>An object of a type (<c>image</c>, <c>bundle</c>, <c>edges</c>, ...) with its attributes and binary data.</summary>
/// <remarks><see cref="Attributes"/> leaves out <c>data</c> and <c>length</c>; <see cref="Data"/> holds the bytes they point at.</remarks>
public sealed record VistaObject(string Type, IReadOnlyList<VistaAttribute> Attributes, byte[] Data) : VistaValue {

  /// <summary>The text of an attribute of the object, or <c>null</c>.</summary>
  public string? this[string name] => this.Attributes.Where(a => a.Name == name).Select(static a => (a.Value as VistaText)?.Text).FirstOrDefault();
}

/// <summary>A named attribute.</summary>
public sealed record VistaAttribute(string Name, VistaValue Value);

/// <summary>The representations a Vista image's samples can have, as <c>Dictionary.c</c> names them.</summary>
public enum VistaRepresentation {
  Bit,
  UByte,
  SByte,
  Short,
  Long,
  Float,
  Double,
}

/// <summary>Names, sizes and ranges of <see cref="VistaRepresentation"/>, from Vista's <c>Type.c</c>.</summary>
public static class VistaRepresentations {

  public static string Name(VistaRepresentation repn) => repn switch {
    VistaRepresentation.Bit => "bit",
    VistaRepresentation.UByte => "ubyte",
    VistaRepresentation.SByte => "sbyte",
    VistaRepresentation.Short => "short",
    VistaRepresentation.Long => "long",
    VistaRepresentation.Float => "float",
    _ => "double",
  };

  public static VistaRepresentation? Parse(string name) => name switch {
    "bit" => VistaRepresentation.Bit,
    "ubyte" => VistaRepresentation.UByte,
    "sbyte" => VistaRepresentation.SByte,
    "short" => VistaRepresentation.Short,
    "long" => VistaRepresentation.Long,
    "float" => VistaRepresentation.Float,
    "double" => VistaRepresentation.Double,
    _ => null,
  };

  /// <summary>Bits a sample.</summary>
  public static int Precision(VistaRepresentation repn) => repn switch {
    VistaRepresentation.Bit => 1,
    VistaRepresentation.UByte or VistaRepresentation.SByte => 8,
    VistaRepresentation.Short => 16,
    VistaRepresentation.Long or VistaRepresentation.Float => 32,
    _ => 64,
  };

  /// <summary>Bytes the samples of <paramref name="count"/> pixels take.</summary>
  public static long Length(VistaRepresentation repn, long count) => repn == VistaRepresentation.Bit ? (count + 7) / 8 : count * (Precision(repn) / 8);

  /// <summary>The range of whole-number representations, for clamping; null for the floating-point ones.</summary>
  public static (double Lowest, double Highest)? Range(VistaRepresentation repn) => repn switch {
    VistaRepresentation.Bit => (0, 1),
    VistaRepresentation.UByte => (0, 255),
    VistaRepresentation.SByte => (-128, 127),
    VistaRepresentation.Short => (-32768, 32767),
    VistaRepresentation.Long => (-2147483648.0, 2147483647.0),
    _ => null,
  };
}

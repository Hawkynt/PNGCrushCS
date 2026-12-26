using System;

namespace FileFormat.Xisf;

/// <summary>A <c>Property</c> element.</summary>
/// <remarks>
/// Scalars, complex numbers and time points keep their text <see cref="Value"/>. Strings keep their
/// decoded text in <see cref="Value"/>. Vectors and matrices keep their decoded, little-endian
/// component bytes in <see cref="Data"/> together with <see cref="Length"/> or
/// <see cref="Rows"/>/<see cref="Columns"/>.
/// </remarks>
public sealed record XisfProperty(string Id, string Type) {
  public string? Value { get; init; }
  public byte[]? Data { get; init; }
  public long Length { get; init; }
  public long Rows { get; init; }
  public long Columns { get; init; }
  public string? Format { get; init; }
  public string? Comment { get; init; }

  /// <summary>Whether <see cref="Type"/> names a vector property type, serialised as a data block with a length.</summary>
  public bool IsVector => this.Type.EndsWith("Vector", StringComparison.Ordinal) || this.Type == "ByteArray";

  /// <summary>Whether <see cref="Type"/> names a matrix property type, serialised as a data block with rows and columns.</summary>
  public bool IsMatrix => this.Type.EndsWith("Matrix", StringComparison.Ordinal);
}

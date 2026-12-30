using System;
using System.Text;

namespace FileFormat.MacResource;

/// <summary>One resource of a classic Mac OS file.</summary>
/// <param name="Type">Its four characters, such as <c>ICN#</c>; one byte each, read as Latin-1.</param>
/// <param name="Id">Its number, unique among those of its type.</param>
/// <param name="Data">Its bytes.</param>
public sealed record MacResource(string Type, short Id, ReadOnlyMemory<byte> Data) {

  private const byte _COMPRESSED = 1;

  /// <summary>Its name in Mac OS Roman, or null where it has none.</summary>
  public byte[]? NameBytes { get; init; }

  /// <summary>Its name, or null where it has none.</summary>
  public string? Name {
    get => this.NameBytes == null ? null : Roman.GetString(this.NameBytes);
    init => this.NameBytes = value == null ? null : Roman.GetBytes(value);
  }

  /// <summary>How the Resource Manager treats it, one bit for each trait.</summary>
  public byte Attributes { get; init; }

  /// <summary>Whether <see cref="Data"/> is packed, which only the System of a Mac undoes.</summary>
  public bool IsCompressed => (this.Attributes & _COMPRESSED) != 0;

  /// <summary>Where its data stood in the file, so that they are written in the same order.</summary>
  internal int Position { get; init; } = int.MaxValue;

  internal static Encoding Roman => CodePagesEncodingProvider.Instance.GetEncoding(10000) ?? Encoding.Latin1;
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace FileFormat.NetCdf;

/// <summary>An array of numbers or characters with a name.</summary>
public sealed class NetCdfVariable {

  /// <summary>What the variable is called.</summary>
  public required string Name { get; init; }

  /// <summary>What its values are stored as.</summary>
  public required NetCdfType Type { get; init; }

  /// <summary>Its dimensions as positions in <see cref="NetCdfFile.Dimensions"/>; the last varies fastest. None for a single value.</summary>
  public IReadOnlyList<int> DimensionIds { get; init; } = [];

  /// <summary>What is said about it.</summary>
  public IReadOnlyList<NetCdfAttribute> Attributes { get; init; } = [];

  /// <summary>The values, high byte first and one record right after the other, however the file spreads them.</summary>
  public byte[] Data {
    get => field ??= this.Source?.Invoke() ?? [];
    init;
  }

  /// <summary>Fetches the values when they are asked for first, where another format has them.</summary>
  internal Func<byte[]>? Source { get; init; }

  /// <summary>Whether what nobody wrote has no value of its own, which files of netCDF-4 can say.</summary>
  internal bool IsNeverFilled { get; init; }

  /// <summary>Finds an attribute by its name, or returns <c>null</c>.</summary>
  public NetCdfAttribute? Attribute(string name) => this.Attributes.FirstOrDefault(a => a.Name == name);

  /// <summary>The values as numbers; characters by their code.</summary>
  public double[] ReadNumbers() {
    var size = NetCdfNumbers.SizeOf(this.Type);
    var result = new double[this.Data.Length / size];
    for (var i = 0; i < result.Length; ++i)
      result[i] = NetCdfNumbers.Read(this.Data.AsSpan(i * size), this.Type, false);

    return result;
  }

  /// <summary>The text of an attribute, or <c>null</c>.</summary>
  internal string? TextOf(string name) => this.Attribute(name)?.Text;

  /// <summary>Whether an attribute has this text, in whatever case.</summary>
  internal bool Says(string name, string text) => text.Equals(this.TextOf(name), StringComparison.OrdinalIgnoreCase);
}

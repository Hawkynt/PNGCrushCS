using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FileFormat.Hdf5;

/// <summary>Values with a name that say something about an object.</summary>
public sealed class Hdf5Attribute {

  /// <summary>The file a value of varying length has to be looked up in, or <c>null</c> where the attribute was made here.</summary>
  internal Hdf5Storage? Storage { get; init; }

  /// <summary>What it is called.</summary>
  public required string Name { get; init; }

  /// <summary>What a value is.</summary>
  public required Hdf5DataType Type { get; init; }

  /// <summary>How many values there are along each dimension; none for a single value, <c>null</c> where there is no value at all.</summary>
  public IReadOnlyList<long>? Dimensions { get; init; } = [];

  /// <summary>The values as the file has them.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>Makes a text.</summary>
  public static Hdf5Attribute Of(string name, string text) {
    var bytes = Encoding.UTF8.GetBytes(text + '\0');
    return new() { Name = name, Type = Hdf5DataType.Text(bytes.Length), Data = bytes };
  }

  /// <summary>Makes one number.</summary>
  public static Hdf5Attribute Of(string name, Hdf5DataType type, double value) => new() { Name = name, Type = type, Data = Hdf5Numbers.ToBytes(type, [value]) };

  /// <summary>Makes a row of numbers.</summary>
  public static Hdf5Attribute Of(string name, Hdf5DataType type, double[] values) => new() { Name = name, Type = type, Dimensions = [values.Length], Data = Hdf5Numbers.ToBytes(type, values) };

  /// <summary>Makes a reference to another object, which has to be in the file too.</summary>
  public static Hdf5Attribute Of(string name, Hdf5Object target) {
    ArgumentNullException.ThrowIfNull(target);
    return new() { Name = name, Type = Hdf5DataType.ObjectReference, Data = BitConverter.GetBytes(target.Id) };
  }

  /// <summary>How many values there are.</summary>
  public int Count => this.Data.Length / this.Type.Size;

  /// <summary>The texts, or an empty list where the values are none.</summary>
  public IReadOnlyList<string> Texts => field ??= this.Type.IsText ? [.. Enumerable.Range(0, this.Count).Select(i => Hdf5Numbers.ReadText(this.Storage, this.Type, this.Data.AsSpan(i * this.Type.Size, this.Type.Size)))] : [];

  /// <summary>The first text, or <c>null</c>.</summary>
  public string? Text => this.Texts.Count > 0 ? this.Texts[0] : null;

  /// <summary>The numbers, also those of arrays; empty where the values are none.</summary>
  public double[] Numbers {
    get {
      var type = this.Type;
      while (type.Class == Hdf5TypeClass.Array)
        type = type.Base!;

      if (!type.IsNumber)
        return [];

      var result = new double[this.Data.Length / type.Size];
      for (var i = 0; i < result.Length; ++i)
        result[i] = type.ReadNumber(this.Data.AsSpan(i * type.Size, type.Size));

      return result;
    }
  }

  /// <summary>The first number, also where it is written as text, or <c>null</c>.</summary>
  public double? Number => this.Text is { } text ? Hdf5Numbers.TryParse(text, out var value) ? value : null : this.Numbers is [var first, ..] ? first : null;

  /// <summary>The identifiers of the objects it refers to, also from lists of varying length.</summary>
  internal ulong[] References => [.. _ReferencesOf(this.Storage, this.Type, this.Data)];

  /// <summary>The same, but the first of each value, or <c>null</c> where a value has none.</summary>
  internal ulong?[] FirstReferences => [.. Enumerable.Range(0, this.Count).Select(i => _ReferencesOf(this.Storage, this.Type, this.Data.AsSpan(i * this.Type.Size, this.Type.Size).ToArray()).Select(static r => (ulong?)r).FirstOrDefault())];

  private static IEnumerable<ulong> _ReferencesOf(Hdf5Storage? storage, Hdf5DataType type, byte[] data) {
    if (type.IsObjectReference) {
      for (var at = 0; at + type.Size <= data.Length; at += type.Size)
        yield return new Hdf5Cursor(data, at, type.Size).Number(Math.Min(type.Size, 8));

      yield break;
    }

    if (type is not { Class: Hdf5TypeClass.VariableLength, IsText: false, Base.IsObjectReference: true } || storage == null)
      yield break;

    for (var at = 0; at + type.Size <= data.Length; at += type.Size)
      foreach (var reference in _ReferencesOf(storage, type.Base!, Hdf5Numbers.ReadList(storage, type, data.AsSpan(at, type.Size))))
        yield return reference;
  }

  /// <inheritdoc/>
  public override string ToString() => $"{this.Name}: {this.Type}[{(this.Dimensions == null ? "" : string.Join(',', this.Dimensions))}]";
}

using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Procreate;

/// <summary>What <c>NSKeyedArchiver</c> made of objects: a flat list of them that point at each other.</summary>
internal sealed class KeyedArchive {

  private readonly object[] _objects;

  public KeyedArchive(byte[] data) {
    if (BinaryPropertyList.Read(data) is not Dictionary<string, object> archive
        || !archive.TryGetValue("$objects", out var objects) || objects is not object[] { Length: > 0 } list
        || !archive.TryGetValue("$top", out var top) || top is not Dictionary<string, object> names
        || !names.TryGetValue("root", out var root))
      throw new InvalidDataException("The document is not a keyed archive.");

    this._objects = list;
    this.Root = this.Follow(root) as Dictionary<string, object> ?? throw new InvalidDataException("The document has no root object.");
  }

  public Dictionary<string, object> Root { get; }

  /// <summary>The value itself, or what it points at; null for the archive's own nothing.</summary>
  public object? Follow(object? value) {
    if (value is PropertyListUid uid)
      value = (uint)uid.Index < (uint)this._objects.Length ? this._objects[uid.Index] : throw new InvalidDataException($"The document has no object {uid.Index}.");
    return value is "$null" ? null : value;
  }

  public object? Get(Dictionary<string, object> from, string key) => from.TryGetValue(key, out var value) ? this.Follow(value) : null;

  public T? Get<T>(Dictionary<string, object> from, string key) where T : class => this.Get(from, key) as T;

  public long? GetInteger(Dictionary<string, object> from, string key) => this.Get(from, key) switch {
    long number => number,
    bool flag => flag ? 1 : 0,
    double number when number == Math.Floor(number) && Math.Abs(number) < 1e15 => (long)number,
    _ => null
  };

  public double? GetNumber(Dictionary<string, object> from, string key) => this.Get(from, key) switch {
    double number when double.IsFinite(number) => number,
    long number => number,
    _ => null
  };

  public bool GetFlag(Dictionary<string, object> from, string key) => this.GetInteger(from, key) is not (null or 0);

  /// <summary>The members of an archived array; none where there is no such array.</summary>
  public IEnumerable<Dictionary<string, object>> GetObjects(Dictionary<string, object> from, string key) {
    if (this.Get<Dictionary<string, object>>(from, key) is not { } array || this.Get<object[]>(array, "NS.objects") is not { } members)
      yield break;

    foreach (var member in members)
      if (this.Follow(member) is Dictionary<string, object> found)
        yield return found;
  }

  public string? ClassOf(Dictionary<string, object> value)
    => this.Get<Dictionary<string, object>>(value, "$class") is { } kind ? this.Get<string>(kind, "$classname") : null;
}

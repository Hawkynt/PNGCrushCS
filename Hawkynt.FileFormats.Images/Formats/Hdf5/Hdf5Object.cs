using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace FileFormat.Hdf5;

/// <summary>Something in an HDF5 file that has a header: a group, a dataset or a type with a name.</summary>
public abstract class Hdf5Object {

  private static long _lastId;

  /// <summary>What references call it: its address in the file it came from, or a number of its own.</summary>
  /// <remarks>Numbers given out here are above any address a file in memory can have.</remarks>
  internal ulong Id { get; init; } = (1UL << 40) + (ulong)Interlocked.Increment(ref _lastId);

  /// <summary>Its first path, such as <c>/images/1</c>; <c>/</c> for the outermost group.</summary>
  public string Path { get; internal set; } = "/";

  /// <summary>The last part of the path.</summary>
  public string Name => this.Path[(this.Path.LastIndexOf('/') + 1)..];

  /// <summary>What is said about it.</summary>
  public IReadOnlyList<Hdf5Attribute> Attributes { get; init; } = [];

  /// <summary>Messages that are kept as they are: a comment and when it was changed.</summary>
  internal IReadOnlyList<(int Type, byte[] Data)> Notes { get; init; } = [];

  /// <summary>Finds an attribute by its name, or returns <c>null</c>.</summary>
  public Hdf5Attribute? Attribute(string name) => this.Attributes.FirstOrDefault(a => a.Name == name);

  internal string? TextOf(string name) => this.Attribute(name)?.Text;

  internal bool Says(string name, string text) => text.Equals(this.TextOf(name)?.Trim(), StringComparison.OrdinalIgnoreCase);

  /// <inheritdoc/>
  public override string ToString() => this.Path;
}

/// <summary>A name in a group.</summary>
/// <param name="Name">The name.</param>
/// <param name="Target">What it stands for, or <c>null</c> where it only leads on.</param>
/// <param name="SoftPath">The path it leads to, or <c>null</c>.</param>
/// <param name="File">The other file the path is in, or <c>null</c>.</param>
public sealed record Hdf5Link(string Name, Hdf5Object? Target, string? SoftPath = null, string? File = null);

/// <summary>Holds other objects under names.</summary>
public sealed class Hdf5Group : Hdf5Object {

  /// <summary>The names, in the order of the file or of the alphabet.</summary>
  public IReadOnlyList<Hdf5Link> Links { get; internal set; } = [];

  /// <summary>Finds an object by the path from here, or returns <c>null</c>; links inside the file are followed.</summary>
  public Hdf5Object? Find(string path) => this._Find(this, path, 0);

  internal Hdf5Object? Find(Hdf5Group root, string path) => root._Find(this, path, 0);

  private Hdf5Object? _Find(Hdf5Group from, string path, int hops) {
    // As many links in a row as the library follows.
    if (hops > 16)
      return null;

    Hdf5Object? at = path.StartsWith('/') ? this : from;
    foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries)) {
      if (part == ".")
        continue;
      if (at is not Hdf5Group group || group.Links.FirstOrDefault(l => l.Name == part) is not { File: null } link)
        return null;

      at = link.Target ?? (link.SoftPath is { } next ? this._Find(group, next, hops + 1) : null);
    }

    return at;
  }

  /// <summary>Everything below, each object once, in the order of the links.</summary>
  internal IEnumerable<Hdf5Object> Descend() {
    var seen = new HashSet<Hdf5Object> { this };
    var stack = new Stack<IEnumerator<Hdf5Link>>();
    stack.Push(this.Links.GetEnumerator());
    while (stack.TryPeek(out var links)) {
      if (!links.MoveNext()) {
        stack.Pop();
        continue;
      }

      if (links.Current.Target is not { } target || !seen.Add(target))
        continue;

      yield return target;
      if (target is Hdf5Group group)
        stack.Push(group.Links.GetEnumerator());
    }
  }
}

/// <summary>A type that has a name of its own, for others to use.</summary>
public sealed class Hdf5NamedType : Hdf5Object {

  /// <summary>The type.</summary>
  public required Hdf5DataType Type { get; init; }
}

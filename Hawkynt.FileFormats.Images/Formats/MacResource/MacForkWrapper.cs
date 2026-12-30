using System;
using System.Collections.Generic;

namespace FileFormat.MacResource;

/// <summary>What carries a resource fork on file systems that have none.</summary>
public enum MacForkWrapperKind {
  /// <summary>Nothing: the file is the resource fork.</summary>
  None,

  /// <summary>AppleSingle: the whole file of a Mac with all that belongs to it.</summary>
  AppleSingle,

  /// <summary>AppleDouble: all of it but the data fork; <c>._name</c> beside <c>name</c>.</summary>
  AppleDouble,

  /// <summary>MacBinary I, II or III.</summary>
  MacBinary,
}

/// <summary>A part of an AppleSingle or AppleDouble file.</summary>
/// <param name="Id">What it is: 1 the data fork, 2 the resource fork, 3 the name, 9 what the Finder knows.</param>
/// <param name="Data">Its bytes; none for the resource fork, which is kept as resources.</param>
public sealed record MacForkEntry(uint Id, ReadOnlyMemory<byte> Data) {

  internal const uint DataFork = 1, ResourceFork = 2;

  /// <summary>Where it stood. Extended attributes of macOS state places in the file, so they have to stay there.</summary>
  internal int Position { get; init; }
}

/// <summary>What there is in a file besides its resources.</summary>
public sealed record MacForkWrapper {
  internal static readonly MacForkWrapper None = new();

  /// <summary>Which wrapper it is.</summary>
  public MacForkWrapperKind Kind { get; init; }

  /// <summary>AppleSingle and AppleDouble: the version, and the 16 bytes behind it. MacBinary: its 128 bytes.</summary>
  public ReadOnlyMemory<byte> Header { get; init; }

  /// <summary>AppleSingle and AppleDouble: the parts, as the file lists them.</summary>
  public IReadOnlyList<MacForkEntry> Entries { get; init; } = [];

  /// <summary>MacBinary: the second header, which no version gave a meaning.</summary>
  public ReadOnlyMemory<byte> SecondHeader { get; init; }

  /// <summary>MacBinary: the data fork.</summary>
  public ReadOnlyMemory<byte> DataFork { get; init; }

  /// <summary>MacBinary: what follows the resource fork, which is the comment of the Finder.</summary>
  public ReadOnlyMemory<byte> Trailer { get; init; }
}

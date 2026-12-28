using System;
using System.Collections.Generic;
using FileFormat.TrueType;

namespace FileFormat.FontCollection;

/// <summary>The different tables of several fonts, each of them once.</summary>
internal sealed class SharedTables {

  private readonly Dictionary<(string Tag, int Length, uint Checksum), List<int>> _byContent = [];
  private readonly List<SfntTable> _tables = [];

  public int Count => this._tables.Count;

  public SfntTable this[int index] => this._tables[index];

  /// <summary>Adds a table unless one of the same tag and content is there already, and tells which one it is.</summary>
  public int Add(SfntTable table) {
    var key = (table.Tag, table.Data.Length, TrueTypeWriter.Checksum(table.Data.Span));
    if (!this._byContent.TryGetValue(key, out var candidates))
      this._byContent.Add(key, candidates = []);

    foreach (var index in candidates)
      if (this._tables[index].Data.Span.SequenceEqual(table.Data.Span))
        return index;

    candidates.Add(this._tables.Count);
    this._tables.Add(table);
    return this._tables.Count - 1;
  }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.ErdasImagine;

/// <summary>An HFA file's header, dictionary and node tree.</summary>
/// <remarks>Converted from <c>HFAOpen</c> in GDAL's <c>hfaopen.cpp</c> and <c>HFAEntry</c> in <c>hfaentry.cpp</c>.</remarks>
internal sealed class HfaDocument {

  /// <summary>The sixteen bytes every HFA file opens with.</summary>
  public static ReadOnlySpan<byte> Signature => "EHFA_HEADER_TAG"u8;

  /// <summary>What a spill (<c>.ige</c>) file opens with.</summary>
  public static ReadOnlySpan<byte> SpillSignature => "ERDAS_IMG_EXTERNAL_RASTER"u8;

  /// <summary>How deep the node tree may go; <c>HFAEntry::FindChildren</c> stops at the same depth.</summary>
  private const int _MAX_DEPTH = 50;

  /// <summary>The size of an <c>Ehfa_Entry</c> record: six pointers, a 64-byte name and a 32-byte type.</summary>
  private const int _ENTRY_BYTES = 24 + 64 + 32;

  private HfaDocument(byte[] data, string? fileName, HfaDictionary dictionary) {
    this.Data = data;
    this.FileName = fileName;
    this.Dictionary = dictionary;
  }

  public byte[] Data { get; }

  /// <summary>The file's name without its directory, which overview and spill references are resolved against.</summary>
  public string? FileName { get; }

  public HfaDictionary Dictionary { get; }
  public HfaNode Root { get; private set; } = null!;

  public static bool HasSignature(ReadOnlySpan<byte> data)
    => data.Length >= Signature.Length && Encoding.ASCII.GetString(data[..Signature.Length]).Equals("EHFA_HEADER_TAG", StringComparison.OrdinalIgnoreCase);

  public static HfaDocument Parse(byte[] data, string? fileName) {
    if (data.Length < 20)
      throw new InvalidDataException($"An HFA file starts with a 20-byte header tag; this one has {data.Length} bytes.");
    if (!HasSignature(data))
      throw new InvalidDataException("Not an ERDAS IMAGINE file: it does not start with EHFA_HEADER_TAG.");

    var headerAt = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16));
    if (headerAt > data.Length - 18L)
      throw new InvalidDataException($"The Ehfa_File header is said to be at {headerAt}, past the end of the {data.Length}-byte file.");

    var header = data.AsSpan((int)headerAt);
    var rootAt = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
    var dictionaryAt = BinaryPrimitives.ReadUInt32LittleEndian(header[14..]);

    var document = new HfaDocument(data, fileName, new(HfaDictionary.ReadText(data, dictionaryAt)));
    var visited = new HashSet<uint>();
    document.Root = document._ReadEntry(rootAt, null, visited)
                    ?? throw new InvalidDataException($"The root entry is said to be at {rootAt}, which is not inside the {data.Length}-byte file.");
    document._ReadChildren(document.Root, 0, visited);
    return document;
  }

  private HfaNode? _ReadEntry(uint position, HfaNode? parent, HashSet<uint> visited) {
    if (position == 0 && parent != null || !visited.Add(position))
      return null;

    // A pointer past the end is a file cut short, not the end of a chain.
    if (position > this.Data.Length - (long)_ENTRY_BYTES)
      throw new InvalidDataException($"An HFA node is said to be at {position}, past the end of the {this.Data.Length}-byte file; it is truncated.");

    var at = this.Data.AsSpan((int)position);
    var dataPosition = BinaryPrimitives.ReadUInt32LittleEndian(at[16..]);
    var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(at[20..]);
    if (dataSize != 0 && dataPosition > this.Data.Length - (long)dataSize)
      throw new InvalidDataException($"An HFA node's {dataSize} bytes of data are said to be at {dataPosition}, past the end of the {this.Data.Length}-byte file; it is truncated.");

    return new(this) {
      Position = position,
      Next = BinaryPrimitives.ReadUInt32LittleEndian(at),
      FirstChild = BinaryPrimitives.ReadUInt32LittleEndian(at[12..]),
      DataPosition = BinaryPrimitives.ReadUInt32LittleEndian(at[16..]),
      DataSize = BinaryPrimitives.ReadUInt32LittleEndian(at[20..]),
      Name = HfaRecord.Text(at.Slice(24, 63)),
      TypeName = HfaRecord.Text(at.Slice(88, 31)),
      Parent = parent,
    };
  }

  /// <summary>Reads the child chain of a node; a chain that loops back on itself is cut where it does, as GDAL cuts it.</summary>
  private void _ReadChildren(HfaNode node, int depth, HashSet<uint> visited) {
    if (depth >= _MAX_DEPTH)
      throw new InvalidDataException("The HFA node tree nests deeper than any real file does, which is a sign of a corrupt tree.");

    for (var child = this._ReadEntry(node.FirstChild, node, visited); child != null; child = this._ReadEntry(child.Next, node, visited)) {
      node.Children.Add(child);
      this._ReadChildren(child, depth + 1, visited);
    }
  }
}

/// <summary>One <c>Ehfa_Entry</c>: a named, typed node, its data and its children.</summary>
internal sealed class HfaNode(HfaDocument document) {

  private HfaRecord? _record;
  private bool _decoded;

  public HfaDocument Document { get; } = document;
  public uint Position { get; init; }
  public uint Next { get; init; }
  public uint FirstChild { get; init; }
  public uint DataPosition { get; init; }
  public uint DataSize { get; init; }
  public string Name { get; init; } = "";
  public string TypeName { get; init; } = "";
  public HfaNode? Parent { get; init; }
  public List<HfaNode> Children { get; } = [];

  /// <summary>The node's data, or an empty span where its pointer leaves the file.</summary>
  public ReadOnlySpan<byte> Data
    => this.DataSize == 0 || this.DataPosition > this.Document.Data.Length - (long)this.DataSize
      ? []
      : this.Document.Data.AsSpan((int)this.DataPosition, (int)this.DataSize);

  /// <summary>The node's fields, decoded through the dictionary, or null where its type or data is missing.</summary>
  public HfaRecord? Record {
    get {
      if (this._decoded)
        return this._record;

      this._decoded = true;
      var type = this.Document.Dictionary.Find(this.TypeName);
      var data = this.Data;
      if (type != null && data.Length > 0)
        this._record = type.Decode(data, 0);

      return this._record;
    }
  }

  /// <summary>A direct child by name, case ignored.</summary>
  public HfaNode? Child(string name) {
    foreach (var child in this.Children)
      if (string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
        return child;

    return null;
  }

  /// <summary>A descendant by a path of names separated by dots, as <c>HFAEntry::GetNamedChild</c> resolves one.</summary>
  public HfaNode? Named(string path) {
    var node = this;
    foreach (var part in path.Split('.')) {
      node = node.Child(part);
      if (node == null)
        return null;
    }

    return node;
  }

  /// <summary>Every descendant of a type, depth first.</summary>
  public IEnumerable<HfaNode> Descendants(string typeName) {
    foreach (var child in this.Children) {
      if (string.Equals(child.TypeName, typeName, StringComparison.OrdinalIgnoreCase))
        yield return child;

      foreach (var below in child.Descendants(typeName))
        yield return below;
    }
  }
}

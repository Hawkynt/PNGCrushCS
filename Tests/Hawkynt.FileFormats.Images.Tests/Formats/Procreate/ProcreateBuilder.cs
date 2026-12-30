using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace FileFormat.Procreate.Tests;

/// <summary>Puts small documents together that the writer would not make.</summary>
internal sealed class ProcreateBuilder(int width, int height, int tileSize = 256) {

  private readonly List<(string Name, byte[] Data)> _parts = [];
  private readonly List<object> _objects = ["$null", "$null"];
  private int _nextId;

  public Dictionary<string, object> Root { get; } = new() {
    ["tileSize"] = tileSize,
    ["orientation"] = 1,
    ["backgroundHidden"] = true
  };

  public string Size { get; set; } = $"{{{width}, {height}}}";

  public PropertyListUid Add(object value) {
    this._objects.Add(value);
    return new(this._objects.Count - 1);
  }

  public ProcreateBuilder Part(string name, byte[] data) {
    this._parts.Add((name, data));
    return this;
  }

  /// <summary>A layer whose only tile is packed as one raw block; without pixels it has no tile.</summary>
  public PropertyListUid Layer(byte[]? pixels, params (string Key, object Value)[] more) {
    var id = $"00000000-0000-4000-8000-{this._nextId++:D12}";
    if (pixels != null)
      this.Part($"{id}/0~0.lz4", RawBlocks(pixels));

    var layer = new Dictionary<string, object> { ["$class"] = this._Class("SilicaLayer"), ["UUID"] = this.Add(id), ["opacity"] = 1d };
    foreach (var (key, value) in more)
      layer[key] = value;
    return this.Add(layer);
  }

  public PropertyListUid Group(double opacity, params PropertyListUid[] members)
    => this.Add(new Dictionary<string, object> { ["$class"] = this._Class("SilicaGroup"), ["opacity"] = opacity, ["children"] = this._Array(members) });

  /// <summary>The document with these layers, the topmost first.</summary>
  public byte[] Build(params PropertyListUid[] layers) {
    this.Root["size"] = this.Add(this.Size);
    if (!this.Root.ContainsKey("unwrappedLayers"))
      this.Root["unwrappedLayers"] = this._Array(layers);
    this._objects[1] = this.Root;
    var archive = BinaryPropertyList.Write(new Dictionary<string, object> {
      ["$archiver"] = "NSKeyedArchiver",
      ["$objects"] = this._objects.ToArray(),
      ["$top"] = new Dictionary<string, object> { ["root"] = new PropertyListUid(1) },
      ["$version"] = 100000
    });
    return Zip([(ProcreatePackage.DocumentPart, archive), .. this._parts]);
  }

  public static byte[] Zip(params (string Name, byte[] Data)[] parts) {
    using var memory = new MemoryStream();
    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
      foreach (var (name, data) in parts) {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(data);
      }

    return memory.ToArray();
  }

  /// <summary>Apple's chain with one block that is not packed, whose header has a single length.</summary>
  public static byte[] RawBlocks(byte[] data) => [.. "bv4-"u8, .. BitConverter.GetBytes(data.Length), .. data, .. "bv4$"u8];

  private PropertyListUid _Class(string name) => this.Add(new Dictionary<string, object> { ["$classname"] = name });

  private PropertyListUid _Array(PropertyListUid[] members) => this.Add(new Dictionary<string, object> { ["NS.objects"] = members.Cast<object>().ToArray() });
}

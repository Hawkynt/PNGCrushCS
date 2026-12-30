using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using FileFormat.Codecs.Cscd;
using FileFormat.Core;

namespace FileFormat.Procreate;

/// <summary>The ZIP package around a document: finds parts and unpacks the tiles of the layers.</summary>
internal sealed class ProcreatePackage : IDisposable {

  public const string DocumentPart = "Document.archive";
  public const string ThumbnailPart = "QuickLook/Thumbnail.png";

  private const int _MaximumParts = 1 << 20;
  private const int _MaximumDocument = 64 << 20;
  private const int _MaximumThumbnail = 64 << 20;

  private readonly ZipArchive _archive;
  private readonly Dictionary<string, Dictionary<(int Column, int Row), ZipArchiveEntry>> _tiles = [];

  public ProcreatePackage(byte[] data) {
    try {
      this._archive = new(new MemoryStream(data, false), ZipArchiveMode.Read, false, Encoding.UTF8);
      if (this._archive.Entries.Count > _MaximumParts)
        throw new InvalidDataException($"The package has {this._archive.Entries.Count} parts.");

      foreach (var entry in this._archive.Entries) {
        if (!TryParseTile(entry.FullName, out var layer, out var column, out var row, out var isLz4))
          continue;

        if (!this._tiles.TryGetValue(layer, out var tiles))
          this._tiles[layer] = tiles = [];

        // Newer versions write LZ4, so of a tile that is there twice that is the newer one.
        if (isLz4 || !tiles.ContainsKey((column, row)))
          tiles[(column, row)] = entry;
      }
    } catch (Exception failure) when (failure is ArgumentException or IOException or NotSupportedException) {
      throw new InvalidDataException($"The package is damaged: {failure.Message}", failure);
    }
  }

  public void Dispose() => this._archive.Dispose();

  public byte[] ReadDocument() => this._Read(DocumentPart, _MaximumDocument) ?? throw new InvalidDataException($"The package has no {DocumentPart}, so it is no Procreate document.");

  public byte[]? ReadThumbnail() => this._Read(ThumbnailPart, _MaximumThumbnail);

  public IReadOnlyCollection<(int Column, int Row)> TilesOf(ProcreateLayer? layer) => layer != null && this._tiles.TryGetValue(layer.Id, out var tiles) ? tiles.Keys : [];

  public bool HasTile(string layer, int column, int row) => this._tiles.TryGetValue(layer, out var tiles) && tiles.ContainsKey((column, row));

  /// <summary>How the tiles of a layer are packed: "LZ4", "LZO1X", or null where it has none.</summary>
  public string? CompressionOf(ProcreateLayer? layer) {
    if (layer != null && this._tiles.TryGetValue(layer.Id, out var tiles))
      foreach (var entry in tiles.Values)
        return entry.FullName.EndsWith(".lz4", StringComparison.Ordinal) ? "LZ4" : "LZO1X";
    return null;
  }

  /// <summary>Unpacks a tile to exactly as many bytes as it has to have; null where the layer has none at that place.</summary>
  public byte[]? ReadTile(string layer, int column, int row, int length) {
    if (!this._tiles.TryGetValue(layer, out var tiles) || !tiles.TryGetValue((column, row), out var entry))
      return null;

    // Neither packing makes anything much larger than it was.
    var packed = _Unzip(entry, length + length / 16 + 1024);
    if (entry.FullName.EndsWith(".lz4", StringComparison.Ordinal))
      return UnpackLz4(packed, length);

    var result = Lzo1x.DecompressBounded(packed, length);
    return result.Length == length ? result : throw new InvalidDataException($"The tile {entry.FullName} has {result.Length} bytes instead of {length}.");
  }

  /// <summary>Unpacks the chain of LZ4 blocks that Apple's compression library writes.</summary>
  internal static byte[] UnpackLz4(ReadOnlySpan<byte> data, int length) {
    var result = new byte[length];
    var produced = 0;
    while (true) {
      if (data.StartsWith("bv4$"u8))
        return produced == length ? result : throw new InvalidDataException($"A tile has {produced} bytes instead of {length}.");
      if (data.Length < 12)
        throw new InvalidDataException("A tile ends before its last block.");

      var isPacked = data.StartsWith("bv41"u8);
      if (!isPacked && !data.StartsWith("bv4-"u8))
        throw new InvalidDataException("A tile has a block of unknown kind.");

      var unpackedLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
      var packedLength = isPacked ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) : unpackedLength;

      // A raw block has only one of the two lengths in Apple's description, and both of them in some files.
      data = data[(isPacked || data.Length >= 12 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) == unpackedLength ? 12 : 8)..];
      if (unpackedLength > length - produced || packedLength > data.Length)
        throw new InvalidDataException("A block of a tile is longer than the tile.");

      var target = result.AsSpan(0, produced + (int)unpackedLength);
      if (!isPacked)
        data[..(int)packedLength].CopyTo(target[produced..]);
      else if (Lz4Block.DecodeInto(data[..(int)packedLength], target, produced) != unpackedLength)
        throw new InvalidDataException("A block of a tile is shorter than it says.");

      produced = target.Length;
      data = data[(int)packedLength..];
    }
  }

  private byte[]? _Read(string name, int limit) => this._archive.GetEntry(name) is { } entry ? _Unzip(entry, limit) : null;

  /// <summary>Unpacks one part, going by what comes out of it and not by the size it announces.</summary>
  private static byte[] _Unzip(ZipArchiveEntry entry, int limit) {
    try {
      using var packed = entry.Open();
      using var unpacked = new MemoryStream();
      var buffer = new byte[16384];
      for (int count; (count = packed.Read(buffer)) > 0;) {
        if (unpacked.Length + count > limit)
          throw new InvalidDataException($"The part {entry.FullName} unpacks to more than {limit} bytes.");
        unpacked.Write(buffer, 0, count);
      }

      return unpacked.ToArray();
    } catch (Exception failure) when (failure is IOException or NotSupportedException or ArgumentException) {
      throw new InvalidDataException($"The part {entry.FullName} is damaged: {failure.Message}", failure);
    }
  }

  /// <summary>Takes a name like <c>5B28C772-E880-4A8A-A4FB-E9D5B46C7126/0~6.lz4</c> apart.</summary>
  internal static bool TryParseTile(string name, out string layer, out int column, out int row, out bool isLz4) {
    (layer, column, row, isLz4) = (string.Empty, 0, 0, name.EndsWith(".lz4", StringComparison.Ordinal));
    if (!isLz4 && !name.EndsWith(".chunk", StringComparison.Ordinal))
      return false;

    var slash = name.IndexOf('/');
    var tilde = name.IndexOf('~');
    if (slash < 1 || tilde < slash)
      return false;

    layer = name[..slash];
    return int.TryParse(name.AsSpan(slash + 1, tilde - slash - 1), NumberStyles.None, CultureInfo.InvariantCulture, out column)
           && int.TryParse(name.AsSpan(tilde + 1, name.LastIndexOf('.') - tilde - 1), NumberStyles.None, CultureInfo.InvariantCulture, out row);
  }
}

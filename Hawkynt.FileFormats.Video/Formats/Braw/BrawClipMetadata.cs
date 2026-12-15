using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using FileFormat.Mp4;
using FileFormat.Riff;

namespace FileFormat.Braw;

/// <summary>A keyed QuickTime metadata value as recorded in a Blackmagic RAW clip.</summary>
/// <param name="Namespace">The four-character key namespace.</param>
/// <param name="Key">A UTF-8 key in the mdta namespace; hexadecimal otherwise.</param>
/// <param name="Type">The original four-byte type indicator, including its namespace.</param>
/// <param name="Locale">The original four-byte locale indicator.</param>
/// <param name="Value">The raw metadata value, without any type conversion.</param>
/// <param name="KeyBytes">The original key bytes, including those of unrecognised namespaces.</param>
public readonly record struct BrawMetadataEntry(
  string Namespace, string Key, uint Type, uint Locale, ReadOnlyMemory<byte> Value, ReadOnlyMemory<byte> KeyBytes);

/// <summary>Reads the movie-level keyed metadata structure defined by QuickTime.</summary>
/// <remarks>
/// Private value types are not interpreted. Index zero is reserved and keys are counted even when
/// their namespace is unknown, since an ilst atom's type is the one-based index of its key.
/// </remarks>
internal static class BrawClipMetadata {

  private static readonly FourCC _MOVIE = new("moov");
  private static readonly FourCC _META = new("meta");
  private static readonly FourCC _KEYS = new("keys");
  private static readonly FourCC _ITEMS = new("ilst");
  private static readonly FourCC _DATA = new("data");

  internal static IReadOnlyList<BrawMetadataEntry> Read(ReadOnlyMemory<byte> file) {
    var result = new List<BrawMetadataEntry>();
    foreach (var movie in BoxScanner.Walk(file, 0, file.Length)) {
      if (movie.Type != _MOVIE)
        continue;

      foreach (var meta in BoxScanner.Children(file, movie))
        if (meta.Type == _META)
          _ReadMeta(file, meta, result);

      break;
    }

    return result;
  }

  private static void _ReadMeta(ReadOnlyMemory<byte> file, Mp4Box meta, List<BrawMetadataEntry> result) {
    Mp4Box? keyTable = null;
    Mp4Box? items = null;
    foreach (var child in BoxScanner.Children(file, meta, Mp4Reader.MetaPrefix(meta))) {
      if (child.Type == _KEYS)
        keyTable ??= child;
      else if (child.Type == _ITEMS)
        items ??= child;
    }

    if (keyTable is not { } keysBox || items is not { } itemsBox)
      return;

    var keys = _ReadKeys(keysBox.Body);
    foreach (var item in BoxScanner.Children(file, itemsBox)) {
      var index = ((uint)item.Type.A << 24) | ((uint)item.Type.B << 16) | ((uint)item.Type.C << 8) | item.Type.D;
      if (index == 0 || index > (uint)keys.Count)
        continue;

      var (keyNamespace, key, keyBytes) = keys[(int)index - 1];
      foreach (var data in BoxScanner.Children(file, item)) {
        if (data.Type != _DATA || data.Body.Length < 8)
          continue;

        var type = BinaryPrimitives.ReadUInt32BigEndian(data.Body.Span[..4]);
        var locale = BinaryPrimitives.ReadUInt32BigEndian(data.Body.Span.Slice(4, 4));
        result.Add(new(keyNamespace, key, type, locale, data.Body[8..], keyBytes));
      }
    }
  }

  private static List<(string Namespace, string Key, ReadOnlyMemory<byte> KeyBytes)> _ReadKeys(ReadOnlyMemory<byte> body) {
    var result = new List<(string, string, ReadOnlyMemory<byte>)>();
    if (body.Length < 8)
      return result;

    var count = BinaryPrimitives.ReadUInt32BigEndian(body.Span.Slice(4, 4));
    var offset = 8;
    for (uint i = 0; i < count && body.Length - offset >= 8; ++i) {
      var size = BinaryPrimitives.ReadUInt32BigEndian(body.Span.Slice(offset, 4));
      if (size < 8 || size > (uint)(body.Length - offset))
        break;

      var keyNamespace = Encoding.Latin1.GetString(body.Span.Slice(offset + 4, 4));
      var keyBytes = body.Slice(offset + 8, (int)size - 8);
      var key = keyNamespace == "mdta" ? Encoding.UTF8.GetString(keyBytes.Span) : Convert.ToHexString(keyBytes.Span);
      result.Add((keyNamespace, key, keyBytes));
      offset += (int)size;
    }

    return result;
  }
}

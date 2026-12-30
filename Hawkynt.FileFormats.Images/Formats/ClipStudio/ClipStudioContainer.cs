using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.ClipStudio;

/// <summary>The outer shell of a document: a chain of chunks with one database and the large pieces of data it names.</summary>
internal sealed class ClipStudioContainer {

  internal const int HeaderSize = 24;
  private const int _ChunkHeaderSize = 16;
  private const int _HeadSize = 40;
  private const int _HeadVersion = 256;
  private const int _FileIdSize = 16;

  internal static ReadOnlySpan<byte> Magic => "CSFCHUNK"u8;

  private readonly byte[] _data;
  private readonly Dictionary<string, (int Offset, int Length)> _externals = [];
  private readonly (int Offset, int Length) _database;

  public ClipStudioContainer(byte[] data) {
    if (!data.AsSpan().StartsWith(Magic))
      throw new InvalidDataException("This is no document of CLIP STUDIO PAINT.");

    this._data = data;
    for (long position = HeaderSize; position + _ChunkHeaderSize <= data.Length;) {
      var header = data.AsSpan((int)position, _ChunkHeaderSize);
      var length = BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
      position += _ChunkHeaderSize;
      if (length > (ulong)(data.Length - position))
        throw new InvalidDataException($"The chunk {Encoding.ASCII.GetString(header[..8])} ends behind the end of the file.");

      var body = data.AsSpan((int)position, (int)length);
      if (header.StartsWith("CHNKExta"u8)) {
        if (body.Length < 8 || BinaryPrimitives.ReadUInt64BigEndian(body) is var idLength && idLength > (ulong)(body.Length - 8))
          throw new InvalidDataException("A piece of data lacks its name.");

        var start = 8 + (int)BinaryPrimitives.ReadUInt64BigEndian(body);
        this._externals[Encoding.ASCII.GetString(body[8..start])] = ((int)position + start, body.Length - start);
      } else if (header.StartsWith("CHNKSQLi"u8))
        this._database = ((int)position, body.Length);
      else if (header.StartsWith("CHNKFoot"u8))
        break;

      position += (long)length;
    }

    if (this._database.Length == 0)
      throw new InvalidDataException("The document has no database.");
  }

  public ReadOnlyMemory<byte> Database => this._data.AsMemory(this._database.Offset, this._database.Length);

  /// <summary>Finds a piece of data by its name. Those that were never saved are named all the same.</summary>
  public bool TryGetExternal(byte[]? id, out ReadOnlyMemory<byte> payload) {
    payload = default;
    if (id == null || !this._externals.TryGetValue(Encoding.ASCII.GetString(id), out var found))
      return false;

    payload = this._data.AsMemory(found.Offset, found.Length);
    return true;
  }

  /// <summary>Where the chunk of each piece of data begins, given the lengths of their payloads.</summary>
  public static long[] OffsetsOf(IReadOnlyList<(string Id, byte[] Payload)> externals) {
    var result = new long[externals.Count];
    long position = HeaderSize + _ChunkHeaderSize + _HeadSize;
    for (var i = 0; i < result.Length; ++i) {
      result[i] = position;
      position += _ChunkHeaderSize + 8 + externals[i].Id.Length + externals[i].Payload.Length;
    }

    return result;
  }

  public static byte[] Assemble(ReadOnlySpan<byte> fileId, IReadOnlyList<(string Id, byte[] Payload)> externals, ReadOnlySpan<byte> database) {
    long databaseOffset = HeaderSize + _ChunkHeaderSize + _HeadSize;
    foreach (var (id, payload) in externals)
      databaseOffset += _ChunkHeaderSize + 8 + id.Length + payload.Length;

    var result = new byte[databaseOffset + _ChunkHeaderSize + database.Length + _ChunkHeaderSize];
    using var stream = new MemoryStream(result);
    Span<byte> number = stackalloc byte[8];

    stream.Write(Magic);
    _Write(result.Length, number);
    _Write(HeaderSize, number);

    stream.Write("CHNKHead"u8);
    _Write(_HeadSize, number);
    _Write(_HeadVersion, number);
    _Write(databaseOffset, number);
    _Write(_FileIdSize, number);
    stream.Write(fileId[.._FileIdSize]);

    foreach (var (id, payload) in externals) {
      stream.Write("CHNKExta"u8);
      _Write(8 + id.Length + payload.Length, number);
      _Write(id.Length, number);
      stream.Write(Encoding.ASCII.GetBytes(id));
      stream.Write(payload);
    }

    stream.Write("CHNKSQLi"u8);
    _Write(database.Length, number);
    stream.Write(database);
    stream.Write("CHNKFoot"u8);
    _Write(0, number);
    return result;

    void _Write(long value, Span<byte> buffer) {
      BinaryPrimitives.WriteInt64BigEndian(buffer, value);
      stream.Write(buffer);
    }
  }
}

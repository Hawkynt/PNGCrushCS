using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.MagicLanternDiff;

/// <summary>One original DIFF chunk, including its type and size prefix.</summary>
public readonly record struct MagicLanternDiffChunk(uint Type, int Offset, ReadOnlyMemory<byte> Data);

/// <summary>Reads the documented chunk framing of Magic Lantern DIFF Amiga animations.</summary>
/// <remarks>
/// The opaque header and compressed chunks survive demuxing; image geometry, timing,
/// palette interpretation, RLE/delta decoding and index semantics are not yet established.
/// See magic-lantern-diff-spec.md for provenance and the supported subset.
/// </remarks>
public sealed class MagicLanternDiffContainer : IVideoContainerReader<MagicLanternDiffContainer> {

  private const int _PREFIX_SIZE = 16;
  private const int _CHUNK_PREFIX_SIZE = 8;
  private const uint _END = 65535;
  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("diff");
  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _chunksAt;

  private MagicLanternDiffContainer(ReadOnlyMemory<byte> data, int chunksAt) {
    this._data = data;
    this._chunksAt = chunksAt;
  }

  /// <summary>The uninterpreted header body, excluding the fixed prefix.</summary>
  public ReadOnlyMemory<byte> Header => this._data[_PREFIX_SIZE..this._chunksAt];

  public static string PrimaryExtension => ".diff";
  public static string[] FileExtensions => [".diff"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && header[..4].SequenceEqual("DIFF"u8)
      && BinaryPrimitives.ReadUInt32BigEndian(header[4..]) == 0x48A89A61 ? true : null;

  public static MagicLanternDiffContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static MagicLanternDiffContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static MagicLanternDiffContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return _Open(File.ReadAllBytes(file.FullName));
  }

  private static MagicLanternDiffContainer _Open(ReadOnlyMemory<byte> data) {
    if (MatchesSignature(data.Span) != true)
      throw new NotSupportedException("The file does not have the Magic Lantern DIFF signature.");
    if (data.Length < _PREFIX_SIZE)
      throw new InvalidDataException("The DIFF header prefix is truncated.");
    if (BinaryPrimitives.ReadUInt32BigEndian(data.Span[8..]) != 0)
      throw new NotSupportedException("DIFF has an unknown nonzero reserved header word.");
    var length = BinaryPrimitives.ReadUInt32BigEndian(data.Span[12..]);
    if (length > (uint)(data.Length - _PREFIX_SIZE))
      throw new InvalidDataException("The DIFF header body extends beyond the file.");
    return new(data, _PREFIX_SIZE + (int)length);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MagicLanternDiffContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecPrivateData = container.Header,
    }];
  }

  /// <summary>Walks bounded chunks in file order, stopping at the end marker before the index.</summary>
  public static IEnumerable<MagicLanternDiffChunk> ReadChunks(MagicLanternDiffContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = container._chunksAt;
    while (true) {
      if (data.Length - at < _CHUNK_PREFIX_SIZE)
        throw new InvalidDataException($"DIFF chunk prefix or end marker is missing at byte {at}.");
      var type = BinaryPrimitives.ReadUInt32BigEndian(data.Span[at..]);
      var size = BinaryPrimitives.ReadUInt32BigEndian(data.Span[(at + 4)..]);
      if (size > (uint)(data.Length - at - _CHUNK_PREFIX_SIZE))
        throw new InvalidDataException($"DIFF chunk {type} at byte {at} extends beyond the file.");
      var total = _CHUNK_PREFIX_SIZE + (int)size;
      yield return new(type, at, data.Slice(at, total));
      at += total;
      if (type == _END)
        yield break;
    }
  }

  /// <summary>Groups initial information and palette updates with the following coded frame.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(MagicLanternDiffContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var start = container._chunksAt;
    foreach (var chunk in ReadChunks(container)) {
      switch (chunk.Type) {
        case 6:
        case 9:
          break;
        case 11:
        case 12:
        case 22:
          var end = chunk.Offset + chunk.Data.Length;
          yield return new(0, container._data[start..end]);
          start = end;
          break;
        case _END:
          if (start != chunk.Offset)
            throw new InvalidDataException("DIFF setup or palette data has no following frame.");
          yield break;
        default:
          throw new NotSupportedException($"DIFF chunk type {chunk.Type} is not documented.");
      }
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(MagicLanternDiffContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(MagicLanternDiffContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _CODEC)] };
  }
}

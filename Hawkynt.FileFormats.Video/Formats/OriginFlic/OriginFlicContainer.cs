using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.FlicVideo;

namespace FileFormat.OriginFlic;

/// <summary>Reads the named FLIC animation objects in an Ultima VII INTR or ENDG IFF archive.</summary>
/// <remarks>
/// Each animation is its own video stream with a local timeline. Other named objects are retained
/// as opaque data streams. Game-script sequencing and speech synchronisation are not inferred.
/// </remarks>
[FormatMimeType("video/x-origin-flic")]
[FormatDetectionPriority(10)]
public sealed class OriginFlicContainer : IVideoContainerReader<OriginFlicContainer> {

  private sealed record _Object(MediaStreamInfo Stream, ReadOnlyMemory<byte> Payload, FliContainer? Flic);

  private readonly List<_Object> _objects;

  private OriginFlicContainer(List<_Object> objects) => this._objects = objects;

  /// <summary>Extension of the game's intro and ending archives.</summary>
  public static string PrimaryExtension => ".dat";

  /// <summary>Recognised filename extensions.</summary>
  public static string[] FileExtensions => [".dat"];

  /// <summary>Checks the FORM type, first chunk type and named FLIC header.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 34 || !header[..4].SequenceEqual("FORM"u8)
        || !(header.Slice(8, 4).SequenceEqual("INTR"u8) || header.Slice(8, 4).SequenceEqual("ENDG"u8))
        || !header.Slice(12, 4).SequenceEqual("FLIC"u8))
      return false;

    var formSize = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
    var objectSize = BinaryPrimitives.ReadUInt32BigEndian(header[16..]);
    var magic = BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
    return formSize >= 12 && objectSize >= 8 + FliReader.HEADER_SIZE
      && (ulong)objectSize + (objectSize & 1u) + 12 <= formSize
      && magic is FliReader.MAGIC_FLI or FliReader.MAGIC_FLC;
  }

  /// <summary>Opens a named animation archive, owning a copy of the input.</summary>
  public static OriginFlicContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  /// <summary>Opens a named animation archive without copying the input.</summary>
  public static OriginFlicContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  /// <summary>Opens a named animation archive from a file.</summary>
  public static OriginFlicContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private static OriginFlicContainer _Open(ReadOnlyMemory<byte> data) {
    if (MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Origin FORM/FLIC signature or first animation header is invalid.");

    var declaredSize = BinaryPrimitives.ReadUInt32BigEndian(data.Span[4..]);
    if (declaredSize != data.Length - 8)
      throw new InvalidDataException("Origin FORM size does not match the archive length.");

    var objects = new List<_Object>();
    var position = 12;
    while (position < data.Length) {
      if (data.Length - position < 8)
        throw new InvalidDataException("Origin IFF object header is truncated.");
      var tag = new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(data.Span[position..]));
      var size = BinaryPrimitives.ReadUInt32BigEndian(data.Span[(position + 4)..]);
      position += 8;

      if (size < 8 || (ulong)size + (size & 1u) > (uint)(data.Length - position))
        throw new InvalidDataException($"Origin IFF object '{tag}' has a truncated payload, name or alignment byte.");

      var name = Encoding.ASCII.GetString(data.Span.Slice(position, 8)).TrimEnd('\0');
      var payload = data.Slice(position + 8, (int)size - 8);
      var index = objects.Count;
      if (tag == CodecTag.FromCharacters("FLIC")) {
        if (payload.Length < FliReader.HEADER_SIZE
            || BinaryPrimitives.ReadUInt16LittleEndian(payload.Span[4..]) is not (FliReader.MAGIC_FLI or FliReader.MAGIC_FLC))
          throw new InvalidDataException($"Origin FLIC object '{name}' does not contain a complete Autodesk FLI/FLC header.");
        var flic = FliReader.Open(payload);
        var stream = FliContainer.Streams(flic)[0];
        objects.Add(new(new MediaStreamInfo {
          Index = index,
          Kind = MediaStreamKind.Video,
          Codec = stream.Codec,
          Name = name,
          Width = stream.Width,
          Height = stream.Height,
          BitsPerPixel = stream.BitsPerPixel,
          TimeBase = stream.TimeBase,
          FrameRate = stream.FrameRate,
          DeclaredFrameCount = stream.DeclaredFrameCount,
        }, payload, flic));
      } else {
        objects.Add(new(new MediaStreamInfo {
          Index = index,
          Kind = MediaStreamKind.Data,
          Codec = tag,
          Name = name,
        }, payload, null));
      }

      position += (int)size + (int)(size & 1u);
    }

    return new(objects);
  }

  /// <summary>Returns the named objects as separate streams in archive order.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(OriginFlicContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._objects.ConvertAll(static obj => obj.Stream);
  }

  /// <summary>Walks each object's packets in archive order.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(OriginFlicContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    foreach (var obj in container._objects)
      foreach (var packet in _Packets(obj))
        yield return packet;
  }

  /// <summary>Walks just the selected object's packets.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(OriginFlicContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return streamIndex >= 0 && streamIndex < container._objects.Count
      ? _Packets(container._objects[streamIndex])
      : [];
  }

  private static IEnumerable<CodedPacket> _Packets(_Object obj) {
    if (obj.Flic is not { } flic) {
      yield return new(obj.Stream.Index, obj.Payload, IsKeyFrame: true);
      yield break;
    }

    foreach (var packet in FliContainer.ReadPackets(flic))
      yield return packet with { StreamIndex = obj.Stream.Index };
  }

  /// <summary>Returns stream metadata for every named object.</summary>
  public static VideoMetadata Metadata(OriginFlicContainer container) {
    var streams = Streams(container);
    var metadata = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      metadata[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = metadata };
  }
}

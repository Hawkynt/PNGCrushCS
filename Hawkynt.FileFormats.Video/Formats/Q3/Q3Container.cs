using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Q3;

/// <summary>Demultiplexes Digital Integration's ANIM/Q3 animation into opaque coded frame records.</summary>
/// <remarks>Wire framing is provisional; see the format's SPEC.md for evidence and limitations.</remarks>
[FormatMimeType("video/x-digital-integration-q3")]
public sealed class Q3Container : IVideoContainerReader<Q3Container> {

  internal const int HeaderSize = 12;
  internal const int FrameHeaderSize = 5;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("Q3  ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _width;
  private readonly int _height;
  private readonly int _count;

  private Q3Container(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Q3 requires a complete ANIM header and positive dimensions.");

    this._data = data;
    this._count = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[4..]);
    this._width = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[6..]);
    this._height = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[8..]);
  }

  public static string PrimaryExtension => ".q3";
  public static string[] FileExtensions => [".q3"];

  // LucasArts SMUSH also opens with ANIM, but follows it with a big-endian chunk size and its AHDR
  // chunk tag where Q3 keeps its height and spare word; those bytes are not a Q3 header.
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= HeaderSize && header[..4].SequenceEqual("ANIM"u8)
       && BinaryPrimitives.ReadUInt16LittleEndian(header[6..]) != 0
       && BinaryPrimitives.ReadUInt16LittleEndian(header[8..]) != 0
       && !header[8..12].SequenceEqual("AHDR"u8) ? true : null;

  public static Q3Container FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static Q3Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static Q3Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Q3Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = VideoCodec,
      CodecId = "q3",
      Width = container._width,
      Height = container._height,
      BitsPerPixel = 8,
      DeclaredFrameCount = container._count,
      ContainerPrivateData = container._data.Slice(10, 2),
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(Q3Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = HeaderSize;
    for (var frame = 0; frame < container._count; ++frame) {
      var length = RecordLength(data.Span[at..]);
      var record = data.Slice(at, length);
      yield return new(0, record, frame, frame,
        IsKeyFrame: IsIndependent(record.Span, container._width, container._height));
      at += length;
    }

    if (at != data.Length)
      throw new InvalidDataException("Q3 contains bytes after its declared frame records.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(Q3Container container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(Q3Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, VideoCodec)] };
  }

  internal static int RecordLength(ReadOnlySpan<byte> record) {
    if (record.Length < FrameHeaderSize)
      throw new InvalidDataException("Q3 frame prefix is truncated.");

    var payloadLength = BinaryPrimitives.ReadUInt32LittleEndian(record[1..]);
    if (payloadLength > (uint)(record.Length - FrameHeaderSize))
      throw new InvalidDataException("Q3 frame payload extends beyond the available data.");

    return FrameHeaderSize + (int)payloadLength;
  }

  internal static bool IsIndependent(ReadOnlySpan<byte> record, int width, int height) {
    var flags = record[0];
    if ((flags & 0x01) == 0)
      return false;
    var payload = record[FrameHeaderSize..];
    if ((flags & 0x20) != 0) {
      if (payload.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(payload) != 768)
        return false;
      payload = payload[4..];
    }

    return payload.Length == 768L + (long)width * height;
  }
}

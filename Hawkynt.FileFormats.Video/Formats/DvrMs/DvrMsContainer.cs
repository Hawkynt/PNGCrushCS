using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Asf;
using FileFormat.Core;

namespace FileFormat.DvrMs;

/// <summary>Microsoft Stream Buffer Engine recordings, built on the ASF container.</summary>
/// <remarks>The ASF GUID alone is not evidence of DVR-MS. Detection checks native declarations
/// and payload extension identifiers in the available header; ordinary ASF remains ASF.</remarks>
[FormatMagicBytes([0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C])]
[FormatDetectionPriority(99)]
[FormatMimeType("video/x-ms-dvr")]
public sealed class DvrMsContainer : IVideoContainerReader<DvrMsContainer> {

  private readonly AsfContainer _asf;

  private DvrMsContainer(AsfContainer asf) => this._asf = asf;

  public static string PrimaryExtension => ".dvr-ms";
  public static string[] FileExtensions => [".dvr-ms"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 30 || !AsfGuid.Equals(header, AsfGuid.Header))
      return false;
    var declared = BinaryPrimitives.ReadUInt64LittleEndian(header[16..]);
    if (declared < 30)
      return false;
    var end = (int)Math.Min(declared, (ulong)header.Length);
    return _HasNativeObjects(header[30..end], inExtension: false);
  }

  private static bool _HasNativeObjects(ReadOnlySpan<byte> objects, bool inExtension) {
    while (objects.Length >= 24) {
      var size = BinaryPrimitives.ReadUInt64LittleEndian(objects[16..]);
      if (size < 24)
        return false;
      var available = (int)Math.Min(size, (ulong)objects.Length);
      var id = objects[..16];
      var body = objects[24..available];

      if (AsfGuid.Equals(id, AsfGuid.StreamProperties) && _NativeStream(body))
        return true;
      if (!inExtension && AsfGuid.Equals(id, AsfGuid.HeaderExtension) && body.Length >= 22
          && _HasNativeObjects(body[22..], inExtension: true))
        return true;
      if (inExtension && AsfGuid.Equals(id, AsfGuid.ExtendedStreamProperties) && _NativeExtension(body))
        return true;

      if (size > (ulong)objects.Length)
        return false;
      objects = objects[available..];
    }

    return false;
  }

  private static bool _NativeStream(ReadOnlySpan<byte> body) {
    if (body.Length < 54)
      return false;
    var length = BinaryPrimitives.ReadUInt32LittleEndian(body[40..]);
    var type = body[54..(54 + (int)Math.Min(length, (uint)(body.Length - 54)))];
    return AsfGuid.Equals(body, AsfGuid.VideoMedia) && type.Length >= 31 && type[27..31].SequenceEqual("DVR "u8)
      || AsfGuid.Equals(body, AsfGuid.BinaryMedia) && (AsfGuid.Equals(type, DvrMsAttributes.AudioMedia) || DvrMsAttributes.CaptionId(type) != null);
  }

  private static bool _NativeExtension(ReadOnlySpan<byte> body) {
    if (body.Length < 64)
      return false;

    var names = BinaryPrimitives.ReadUInt16LittleEndian(body[60..]);
    var extensions = BinaryPrimitives.ReadUInt16LittleEndian(body[62..]);
    var tail = body[64..];
    for (var i = 0; i < names; ++i) {
      if (tail.Length < 4)
        return false;
      var length = BinaryPrimitives.ReadUInt16LittleEndian(tail[2..]);
      if (length > tail.Length - 4)
        return false;
      tail = tail[(4 + length)..];
    }

    for (var i = 0; i < extensions; ++i) {
      if (tail.Length < 22)
        return false;
      var guid = new Guid(tail[..16]);
      if (guid == AsfPayloadExtension.TimingId || guid == AsfPayloadExtension.VideoFrameId)
        return true;
      var length = BinaryPrimitives.ReadUInt32LittleEndian(tail[18..]);
      if (length > (uint)(tail.Length - 22))
        return false;
      tail = tail[(22 + (int)length)..];
    }

    return tail.Length >= 24 && AsfGuid.Equals(tail, AsfGuid.StreamProperties)
      && BinaryPrimitives.ReadUInt64LittleEndian(tail[16..]) >= 24 && _NativeStream(tail[24..]);
  }

  public static DvrMsContainer FromSpan(ReadOnlySpan<byte> data) => new(AsfContainer.FromSpan(data));
  public static DvrMsContainer FromBytes(byte[] data) => new(AsfContainer.FromBytes(data));
  public static DvrMsContainer FromFile(FileInfo file) => new(AsfContainer.FromFile(file));
  public static IReadOnlyList<MediaStreamInfo> Streams(DvrMsContainer container) => AsfContainer.Streams(container._asf);
  public static VideoMetadata Metadata(DvrMsContainer container) => AsfContainer.Metadata(container._asf);
  public static IEnumerable<CodedPacket> ReadPackets(DvrMsContainer container) => AsfContainer.ReadPackets(container._asf);
  public static IEnumerable<CodedPacket> ReadPackets(DvrMsContainer container, int streamIndex) => AsfContainer.ReadPackets(container._asf, streamIndex);

  /// <summary>Reads a video stream from a restartable key picture at or before the requested millisecond timestamp.</summary>
  /// <remarks>A valid fixed-packet ASF Simple Index is used as a hint. Missing, malformed or
  /// unsuitable indexes fall back to scanning; no index is trusted to prove a decoder restart.</remarks>
  public static IEnumerable<CodedPacket> ReadPacketsFrom(DvrMsContainer container, int streamIndex, long timestamp) {
    ArgumentNullException.ThrowIfNull(container);
    var asf = container._asf;
    if ((uint)streamIndex >= (uint)asf.StreamInfos.Count)
      throw new ArgumentOutOfRangeException(nameof(streamIndex));
    if (asf.StreamInfos[streamIndex].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("DVR-MS key-picture seeking requires a video stream.");

    return _Seek(asf, streamIndex, timestamp);
  }

  private static IEnumerable<CodedPacket> _Seek(AsfContainer asf, int streamIndex, long timestamp) {
    // Simple Index entries describe the first video stream, not every video stream.
    var firstVideo = asf.StreamInfos.First(s => s.Kind == MediaStreamKind.Video).Index;
    if (firstVideo == streamIndex && AsfSimpleIndex.FindPacket(asf, timestamp) is > 0 and var packetNumber) {
      var indexed = AsfContainer.ReadPacketsFromPacket(asf, streamIndex, packetNumber);
      var restart = _FindRestart(indexed, timestamp);
      if (restart >= 0) {
        foreach (var packet in indexed.Skip(restart))
          yield return packet;
        yield break;
      }
    }

    var packets = AsfContainer.ReadPackets(asf, streamIndex);
    var ordinal = Math.Max(0, _FindRestart(packets, timestamp));
    foreach (var packet in packets.Skip(ordinal))
      yield return packet;
  }

  private static int _FindRestart(IEnumerable<CodedPacket> packets, long timestamp) {
    var ordinal = 0;
    var restart = -1;
    foreach (var packet in packets) {
      if (packet.IsKeyFrame && packet.PresentationTimestamp is { } time && _HasSequenceHeader(packet.Data.Span)) {
        if (time > timestamp)
          break;
        restart = ordinal;
      }
      ++ordinal;
    }
    return restart;
  }

  private static bool _HasSequenceHeader(ReadOnlySpan<byte> data) {
    var sequence = data.IndexOf(new byte[] { 0, 0, 1, 0xB3 });
    var picture = data.IndexOf(new byte[] { 0, 0, 1, 0 });
    return sequence >= 0 && picture > sequence;
  }
}

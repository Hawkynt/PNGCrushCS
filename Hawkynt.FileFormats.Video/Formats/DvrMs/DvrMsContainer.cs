using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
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
}

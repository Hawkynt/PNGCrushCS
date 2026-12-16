using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Cdg;

/// <summary>A raw CD+Graphics R-W subchannel packet stream, with one graphics packet every 1/300 second.</summary>
/// <remarks>Framing and key flags follow FFmpeg's LGPL demuxer; see SPEC.md and the attribution notice beside this file.</remarks>
[FormatMimeType("application/x-cdg")]
[FormatDetectionPriority(999)]
public sealed class CdgContainer : IVideoContainerReader<CdgContainer> {

  internal const int PacketSize = 24;
  internal const int PacketsPerSecond = 300;
  internal static readonly CodecTag Codec = CodecTag.FromCharacters("CDG ");
  internal static readonly Rational PacketTimeBase = new(1, PacketsPerSecond);

  private readonly ReadOnlyMemory<byte> _data;

  private CdgContainer(ReadOnlyMemory<byte> data) {
    if (data.IsEmpty)
      throw new InvalidDataException("A CD+G stream cannot be empty.");
    this._data = data;
  }

  public static string PrimaryExtension => ".cdg";
  public static string[] FileExtensions => [".cdg"];

  /// <summary>Recognises the masked command pattern, not a unique magic number.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var hasGraphics = false;
    for (var at = 0; at <= header.Length - PacketSize; at += PacketSize)
      switch (header[at] & 0x3F) {
        case 0:
          break;
        case 9:
          hasGraphics = true;
          break;
        default:
          return false;
      }
    return hasGraphics ? true : null;
  }

  // The registry can inspect a file with a long idle lead-in without allocating the whole file.
  internal static bool MatchesFile(Stream stream) {
    stream.Position = 0;
    Span<byte> buffer = stackalloc byte[PacketSize * 128];
    var remaining = stream.Length / PacketSize * PacketSize;
    var hasGraphics = false;
    while (remaining > 0) {
      var size = (int)Math.Min(remaining, buffer.Length);
      stream.ReadExactly(buffer[..size]);
      switch (MatchesSignature(buffer[..size])) {
        case false:
          return false;
        case true:
          hasGraphics = true;
          break;
      }
      remaining -= size;
    }
    return hasGraphics;
  }

  public static CdgContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static CdgContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static CdgContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CdgContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = "cdgraphics",
      Width = 300, Height = 216, BitsPerPixel = 4,
      TimeBase = PacketTimeBase, FrameRate = new(PacketsPerSecond, 1),
      DeclaredFrameCount = container._data.Length / PacketSize,
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(CdgContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    for (var at = 0; at < data.Length; at += PacketSize) {
      if (data.Length - at < PacketSize)
        throw new InvalidDataException($"CD+G packet at byte {at} is truncated: {data.Length - at} of {PacketSize} bytes.");
      var packet = data.Slice(at, PacketSize);
      var timestamp = at / PacketSize;
      yield return new(0, packet, timestamp, timestamp, 1, _IsKeyFrame(packet.Span, timestamp));
    }
  }

  private static bool _IsKeyFrame(ReadOnlySpan<byte> packet, int index)
    => index == 0 || ((packet[0] & 0x3F) == 9 && (packet[1] & 0x3F) == 1 && (packet[5] & 0x0F) == 0);

  public static IEnumerable<CodedPacket> ReadPackets(CdgContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(CdgContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() {
      Duration = PacketTimeBase.Scale(container._data.Length / PacketSize),
      Streams = [new(0, MediaStreamKind.Video, Codec)],
    };
  }
}

using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Flv;

namespace FileFormat.Kux;

/// <summary>A Youku KUX recording containing an embedded FLV tag stream.</summary>
/// <remarks>
/// The envelope constants follow FFmpeg's LGPL-2.1-or-later KUX demuxer (see FORMAT.md).
/// The opaque prefix is not a packet stream. All tag interpretation is shared with FLV.
/// KUX is read-only: the proprietary prefix has no documented writer.
/// </remarks>
public sealed class KuxContainer : IVideoContainerReader<KuxContainer> {

  private const int _FLV_OFFSET = 0xE40000;

  private readonly FlvContainer _flv;

  private KuxContainer(FlvContainer flv) => this._flv = flv;

  public static string PrimaryExtension => ".kux";

  public static string[] FileExtensions => [".kux"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.StartsWith("KDK\0\0"u8) ? true : null;

  public static KuxContainer FromSpan(ReadOnlySpan<byte> data) {
    _ValidateEnvelope(data);
    return new(FlvReader.FromEmbeddedFlv(data.ToArray(), _FLV_OFFSET));
  }

  public static KuxContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    _ValidateEnvelope(data);
    return new(FlvReader.FromEmbeddedFlv(data, _FLV_OFFSET));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(KuxContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return FlvContainer.Streams(container._flv);
  }

  public static VideoMetadata Metadata(KuxContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return FlvContainer.Metadata(container._flv);
  }

  public static IEnumerable<CodedPacket> ReadPackets(KuxContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return FlvContainer.ReadPackets(container._flv);
  }

  public static IEnumerable<CodedPacket> ReadPackets(KuxContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return FlvContainer.ReadPackets(container._flv, streamIndex);
  }

  private static void _ValidateEnvelope(ReadOnlySpan<byte> data) {
    if (MatchesSignature(data) != true)
      throw new InvalidDataException("Invalid KUX signature.");
    if (data.Length < _FLV_OFFSET + 13)
      throw new InvalidDataException("KUX is truncated before its embedded FLV header and initial tag size.");
  }
}

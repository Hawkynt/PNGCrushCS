using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Dmv;

/// <summary>Brainstorm Technology DMV: fixed-size blocks holding a pair of pictures and audio.</summary>
/// <remarks>
/// The coded regions are opaque, including the per-block palette and video padding.
/// See SPEC.md for the documented framing and the limits of the available evidence.
/// </remarks>
[FormatMimeType("video/x-dmv")]
public sealed class DmvContainer : IVideoContainerReader<DmvContainer> {

  internal const int BlockSize = 0xAB15;
  internal const int VideoSize = 0x9D4D;
  internal const int AudioSize = BlockSize - VideoSize;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("dmv ");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("dmva");

  private readonly ReadOnlyMemory<byte> _data;

  private DmvContainer(ReadOnlyMemory<byte> data) {
    if (data.IsEmpty)
      throw new InvalidDataException("A DMV film must contain at least one block.");
    this._data = data;
  }

  public static string PrimaryExtension => ".dmv";
  public static string[] FileExtensions => [".dmv"];

  // Neither a magic nor a reliable byte-only probe is documented.
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;

  public static DmvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static DmvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static DmvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Two streams, with local codec identifiers and no invented playback parameters.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(DmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [
      new() { Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "dmv" },
      new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec, CodecId = "dmv-audio" },
    ];
  }

  public static VideoMetadata Metadata(DmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, VideoCodec), new(1, MediaStreamKind.Audio, AudioCodec)] };
  }

  /// <summary>Walks complete pairs of pictures and audio regions, without copying their bytes.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(DmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    for (var at = 0; at < data.Length; at += BlockSize) {
      if (data.Length - at < BlockSize)
        throw new InvalidDataException($"The DMV block at byte {at} is truncated: {data.Length - at} of {BlockSize} bytes remain.");

      yield return new(0, data.Slice(at, VideoSize));
      yield return new(1, data.Slice(at + VideoSize, AudioSize));
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(DmvContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }
}

/// <summary>Reassembles existing DMV video and audio regions without re-encoding them.</summary>
/// <remarks>No external tool has verified the output; this is a packet-copy writer only.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class DmvWriter : IVideoContainerWriter<DmvWriter> {

  private readonly MemoryStream _output = new();
  private bool _expectAudio;
  private bool _finished;

  private DmvWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 2 || streams[0].Index != 0 || streams[1].Index != 1
        || streams[0].Kind != MediaStreamKind.Video || streams[1].Kind != MediaStreamKind.Audio
        || !streams[0].Codec.EqualsIgnoringCase(DmvContainer.VideoCodec)
        || !streams[1].Codec.EqualsIgnoringCase(DmvContainer.AudioCodec))
      throw new NotSupportedException("DMV packet copy requires DMV video and opaque DMV audio, in that order.");

    if (!streams[0].ContainerPrivateData.IsEmpty || !streams[1].ContainerPrivateData.IsEmpty
        || !streams[0].CodecPrivateData.IsEmpty || !streams[1].CodecPrivateData.IsEmpty)
      throw new NotSupportedException("DMV has no separate stream configuration or private data fields.");
  }

  public static string PrimaryExtension => ".dmv";
  public static string[] FileExtensions => [".dmv"];

  public static DmvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The DMV writer has already been finished.");
    var expectedStream = this._expectAudio ? 1 : 0;
    var expectedSize = this._expectAudio ? DmvContainer.AudioSize : DmvContainer.VideoSize;
    if (packet.StreamIndex != expectedStream || packet.Data.Length != expectedSize)
      throw new InvalidDataException($"DMV expects stream {expectedStream} with exactly {expectedSize} bytes.");
    if (!packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("DMV has no separate packet-private data field.");

    this._output.Write(packet.Data.Span);
    this._expectAudio = !this._expectAudio;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The DMV writer has already been finished.");
    if (this._expectAudio || this._output.Length == 0)
      throw new InvalidDataException("DMV requires at least one complete video/audio block.");
    this._finished = true;
    return this._output.ToArray();
  }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Sbv;

/// <summary>Repackages existing independent SBV wavelet packets without encoding pictures.</summary>
/// <remarks>No external oracle has verified the output yet; no raw image mode is defined.</remarks>
[VerifiedBy]
public sealed class SbvWriter : IVideoContainerWriter<SbvWriter> {

  private readonly MediaStreamInfo _stream;
  private readonly List<CodedPacket> _packets = [];
  private long _payloadBytes;
  private bool _finished;

  private SbvWriter(MediaStreamInfo stream) => this._stream = stream;

  public static string PrimaryExtension => ".sbv";
  public static string[] FileExtensions => [".sbv"];

  public static SbvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("SBV carries only one video stream; audio, subtitle and data streams are not supported.");

    var stream = streams[0];
    if (stream.Codec != SbvContainer.Codec || stream.CodecId is not (null or "sbv"))
      throw new NotSupportedException($"SBV cannot carry codec {stream.CodecId ?? stream.Codec.ToString()}.");
    if (stream.Width <= 0 || stream.Height <= 0 || stream.TimeBase != new Rational(1, 1000))
      throw new NotSupportedException("SBV requires positive dimensions and a millisecond time base.");
    if (!stream.ContainerPrivateData.IsEmpty || !stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("SBV has no separate private stream data field.");

    if (stream.Language != null || stream.Name != null || metadata.Title != null || metadata.Artist != null
        || metadata.Album != null || metadata.EncodedBy != null || metadata.CreationTime != null
        || metadata.Duration != null || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0)
      throw new NotSupportedException("SBV has no descriptive metadata or explicit duration field.");
    foreach (var item in metadata.Streams)
      if (item.Index != 0 || item.Kind != MediaStreamKind.Video || item.Codec != SbvContainer.Codec
          || item.Language != null || item.Name != null)
        throw new NotSupportedException("SBV cannot represent the supplied stream metadata.");

    return new(stream);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The SBV writer has already been finished.");
    if (packet.StreamIndex != 0 || packet.Data.IsEmpty || !packet.IsKeyFrame)
      throw new InvalidDataException("SBV needs nonempty independent pictures in stream zero.");
    if (packet.PresentationTimestamp is not { } timestamp || timestamp is < 0 or > uint.MaxValue
        || packet.DecodeTimestamp is { } dts && dts != timestamp
        || this._packets.Count != 0 && timestamp < this._packets[^1].PresentationTimestamp)
      throw new InvalidDataException("SBV needs nondecreasing unsigned 32-bit display timestamps, without reordering.");
    if (!packet.ContainerPrivateData.IsEmpty || packet.FragmentOffsets is { } fragments && (fragments.Count != 1 || fragments[0] != 0))
      throw new NotSupportedException("SBV has no packet side-data or fragment table.");
    if (packet.Duration != null)
      throw new NotSupportedException("SBV stores display times, not explicit packet durations.");
    if (SbvContainer.HeaderSize + (this._packets.Count + 1L) * SbvContainer.IndexEntrySize
        + this._payloadBytes + packet.Data.Length > Array.MaxLength)
      throw new InvalidDataException("SBV output exceeds the managed file size limit.");

    this._packets.Add(packet);
    this._payloadBytes += packet.Data.Length;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The SBV writer has already been finished.");
    if (this._packets.Count == 0)
      throw new InvalidDataException("SBV needs at least one frame.");

    this._finished = true;
    var indexEnd = SbvContainer.HeaderSize + this._packets.Count * SbvContainer.IndexEntrySize;
    var file = new byte[indexEnd + (int)this._payloadBytes];
    "SBV0"u8.CopyTo(file);
    _WriteWord(file, 4, (uint)this._stream.Width);
    _WriteWord(file, 8, (uint)this._stream.Height);
    _WriteWord(file, 12, (uint)this._packets.Count);
    var offset = indexEnd;
    for (var i = 0; i < this._packets.Count; ++i) {
      var packet = this._packets[i];
      var indexAt = SbvContainer.HeaderSize + i * SbvContainer.IndexEntrySize;
      _WriteWord(file, indexAt, (uint)packet.PresentationTimestamp!.Value);
      _WriteWord(file, indexAt + 4, (uint)offset);
      packet.Data.Span.CopyTo(file.AsSpan(offset));
      offset += packet.Data.Length;
    }

    return file;
  }

  private static void _WriteWord(byte[] file, int offset, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(offset, 4), value);
}

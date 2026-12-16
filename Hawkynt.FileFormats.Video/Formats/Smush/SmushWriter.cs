using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Smush;

/// <summary>Packet-copy muxer for streams obtained from the SMUSH demuxer.</summary>
public sealed class SmushWriter : IVideoContainerWriter<SmushWriter> {

  private readonly MemoryStream _output = new();
  private readonly MemoryStream _frame = new();
  private readonly bool _sanm;
  private readonly int _streamCount;
  private long _video, _audio;
  private uint? _group;
  private bool _finished;

  private SmushWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0].ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("SMUSH remux needs the original ANIM/AHDR or SANM/SHDR/FLHD header.");
    var header = streams[0].ContainerPrivateData;
    var original = SmushContainer.Streams(SmushContainer.FromSpan(header.Span));
    if (original.Count != streams.Count || original[0].ContainerPrivateData.Length != header.Length)
      throw new NotSupportedException("SMUSH stream layout does not match the retained header.");
    for (var i = 0; i < streams.Count; ++i) {
      var expected = original[i];
      var actual = streams[i];
      if (actual.Index != i || actual.Kind != expected.Kind || actual.Codec != expected.Codec
          || actual.Width != expected.Width || actual.Height != expected.Height
          || actual.SampleRate != expected.SampleRate || actual.Channels != expected.Channels
          || !actual.TimeBase.Equals(expected.TimeBase)
          || !actual.CodecPrivateData.Span.SequenceEqual(expected.CodecPrivateData.Span))
        throw new NotSupportedException($"SMUSH stream {i} does not match the retained header.");
    }
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null
        || metadata.EncodedBy != null || metadata.CreationTime != null || metadata.CoverArt.Count != 0
        || metadata.TextEntries.Count != 0 || metadata.Duration != null)
      throw new NotSupportedException("SMUSH packet copy cannot represent new container metadata.");
    foreach (var stream in metadata.Streams)
      if ((uint)stream.Index >= (uint)original.Count || stream.Kind != original[stream.Index].Kind
          || stream.Codec != original[stream.Index].Codec || stream.Language != null || stream.Name != null)
        throw new NotSupportedException($"SMUSH cannot represent new metadata for stream {stream.Index}.");
    this._sanm = header.Span.StartsWith("SANM"u8);
    this._streamCount = streams.Count;
    this._output.Write(header.Span);
  }

  public static string PrimaryExtension => ".san";
  public static string[] FileExtensions => [".san", ".snm", ".nut"];
  public static SmushWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("SMUSH writer is finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streamCount)
      throw new InvalidDataException($"Unknown SMUSH stream {packet.StreamIndex}.");
    var video = packet.StreamIndex == 0;
    var timestamp = video ? this._video : this._audio;
    var duration = video ? 1 : SmushContainer.WaveDuration(packet.Data.Span);
    if (packet.PresentationTimestamp != timestamp || packet.DecodeTimestamp != timestamp || packet.Duration != duration)
      throw new NotSupportedException("SMUSH remux requires sequential frame/sample timing.");

    if (!this._sanm) {
      if (!packet.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException("SMUSH ANIM does not use packet-local frame grouping.");
      _WriteChunk(this._output, "FRME"u8, packet.Data.Span);
    } else {
      if (packet.ContainerPrivateData.Length != 4)
        throw new NotSupportedException("SMUSH SANM packet needs its original FRME group number.");
      var group = BinaryPrimitives.ReadUInt32LittleEndian(packet.ContainerPrivateData.Span);
      if (this._group != group) {
        if (group != (this._group is { } previous ? (long)previous + 1 : 0))
          throw new NotSupportedException("SMUSH SANM frame groups must be contiguous and in storage order.");
        this._FlushFrame();
        this._group = group;
      }
      _WriteChunk(this._frame, video ? "Bl16"u8 : "Wave"u8, packet.Data.Span);
    }
    if (video)
      ++this._video;
    else
      this._audio += duration;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("SMUSH writer is finished.");
    this._finished = true;
    this._FlushFrame();
    if (this._video == 0 || this._video > (this._sanm ? uint.MaxValue : ushort.MaxValue))
      throw new InvalidDataException("SMUSH frame count does not fit its header.");
    var result = this._output.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), (uint)(result.Length - 8));
    if (this._sanm)
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(18), (uint)this._video);
    else
      BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(18), (ushort)this._video);
    return result;
  }

  private void _FlushFrame() {
    if (this._frame.Length == 0)
      return;
    _WriteChunk(this._output, "FRME"u8, this._frame.GetBuffer().AsSpan(0, (int)this._frame.Length));
    this._frame.SetLength(0);
    this._frame.Position = 0;
  }

  private static void _WriteChunk(Stream stream, ReadOnlySpan<byte> tag, ReadOnlySpan<byte> payload) {
    Span<byte> size = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(size, (uint)payload.Length);
    stream.Write(tag);
    stream.Write(size);
    stream.Write(payload);
  }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.LegendQ;

/// <summary>Writes Legend Q from complete packet copies or from freshly encoded picture packets.</summary>
/// <remarks>
/// A stream with the original fixed header (container private data) is reassembled from each chunk's
/// recorded offset, preserving the original interleaving. A freshly encoded stream brings its header
/// as codec private data; its chunks are written in packet order, and the picture count and the
/// offset of the first chunk after the leading palette and mode chunks are filled in, as Legend's own
/// version 4 files have them.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class LegendQWriter : IVideoContainerWriter<LegendQWriter> {

  private readonly ReadOnlyMemory<byte> _header;
  private readonly LegendQContainer.Header _geometry;
  private readonly bool _hasAudio;
  private readonly SortedDictionary<int, ReadOnlyMemory<byte>> _chunks = [];
  private readonly List<ReadOnlyMemory<byte>> _sequence = [];
  private readonly bool _fresh;
  private int _pictures;
  private bool _finished;

  private LegendQWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0
        || streams[0].Kind != MediaStreamKind.Video || streams[0].Codec != LegendQContainer.VideoCodec)
      throw new NotSupportedException("Legend Q packet copy requires QVID video stream 0.");
    if (streams.Count == 2 && (streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio
        || (streams[1].Codec != new CodecTag(1) && streams[1].Codec != LegendQContainer.OpaqueAudioCodec)))
      throw new NotSupportedException("Legend Q supports only its original PCM or opaque QPCM audio stream 1.");

    this._fresh = streams[0].ContainerPrivateData.IsEmpty;
    this._header = this._fresh ? streams[0].CodecPrivateData.ToArray() : streams[0].ContainerPrivateData;
    this._geometry = LegendQContainer.ParseHeader(this._header.Span);
    if (this._fresh && streams.Count != 1)
      throw new NotSupportedException("A freshly encoded Legend Q stream is written without audio.");
    if (this._header.Length != this._geometry.Length || streams[0].Width != this._geometry.Width
        || streams[0].Height != this._geometry.Height)
      throw new NotSupportedException("Legend Q needs the original fixed header and picture geometry.");
    this._hasAudio = streams.Count == 2;
  }

  public static string PrimaryExtension => ".q";
  public static string[] FileExtensions => [".q"];
  public static LegendQWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Legend Q writer has already been finished.");
    var offsets = packet.ContainerPrivateData.Span;
    if (this._fresh) {
      this._Append(packet);
      return;
    }
    if (offsets.IsEmpty || offsets.Length % 4 != 0)
      throw new InvalidDataException("Legend Q packet is missing original chunk offsets.");

    if (packet.StreamIndex == 1 && this._hasAudio) {
      if (offsets.Length != 4)
        throw new InvalidDataException("Legend Q audio packet must describe one chunk.");
      var audio = new byte[checked(LegendQContainer.ChunkHeaderSize + packet.Data.Length)];
      BinaryPrimitives.WriteUInt32LittleEndian(audio.AsSpan(2), (uint)packet.Data.Length);
      packet.Data.Span.CopyTo(audio.AsSpan(LegendQContainer.ChunkHeaderSize));
      this._Add(BinaryPrimitives.ReadInt32LittleEndian(offsets), audio);
      return;
    }
    if (packet.StreamIndex != 0)
      throw new NotSupportedException($"Legend Q does not support stream {packet.StreamIndex}.");

    var position = 0;
    var pictures = 0;
    for (var i = 0; i < offsets.Length; i += 4) {
      if (!LegendQContainer.TryChunk(packet.Data.Span, position, out var chunk) || chunk.Kind is 0 or 0xffff)
        throw new InvalidDataException("Legend Q video packet must contain complete non-audio chunks.");
      this._Add(BinaryPrimitives.ReadInt32LittleEndian(offsets[i..]), packet.Data.Slice(position, chunk.Length));
      position += chunk.Length;
      if (chunk.CompletesPicture)
        ++pictures;
    }
    if (position != packet.Data.Length || pictures > 1)
      throw new InvalidDataException("Legend Q video packet has inconsistent chunk framing.");
    this._pictures += pictures;
  }

  private void _Append(CodedPacket packet) {
    if (packet.StreamIndex != 0 || !packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("A freshly encoded Legend Q stream has only video packets without chunk offsets.");
    var position = 0;
    var pictures = 0;
    while (position < packet.Data.Length) {
      if (!LegendQContainer.TryChunk(packet.Data.Span, position, out var chunk) || chunk.Kind is 0 or 8 or 0xffff)
        throw new InvalidDataException("Legend Q video packet must contain complete non-audio chunks.");
      this._sequence.Add(packet.Data.Slice(position, chunk.Length));
      position += chunk.Length;
      if (chunk.CompletesPicture)
        ++pictures;
    }
    if (pictures > 1 || this._pictures + pictures > ushort.MaxValue)
      throw new InvalidDataException("Legend Q video packet has inconsistent chunk framing or too many pictures.");
    this._pictures += pictures;
  }

  private byte[] _FinishFresh() {
    if (this._pictures == 0)
      throw new InvalidDataException("Legend Q needs at least one picture.");
    var header = this._header.ToArray();
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)this._pictures);
    var data = (long)header.Length;
    foreach (var chunk in this._sequence) {
      var kind = BinaryPrimitives.ReadUInt16LittleEndian(chunk.Span);
      if (kind is not (1 or 6 or 7))
        break;
      data += chunk.Length;
    }
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)data);

    using var output = new MemoryStream();
    output.Write(header);
    foreach (var chunk in this._sequence)
      output.Write(chunk.Span);
    output.Write(new byte[] { 0xff, 0xff, 0, 0, 0, 0 });
    return output.ToArray();
  }

  private void _Add(int offset, ReadOnlyMemory<byte> chunk) {
    if (offset < this._geometry.Length || this._chunks.ContainsKey(offset))
      throw new InvalidDataException("Legend Q packet has a duplicate or invalid chunk offset.");
    this._chunks.Add(offset, chunk);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Legend Q writer has already been finished.");
    this._finished = true;
    if (this._fresh)
      return this._FinishFresh();
    if (this._pictures != this._geometry.Pictures)
      throw new InvalidDataException("Legend Q packet copy requires every declared picture.");

    using var output = new MemoryStream();
    output.Write(this._header.Span);
    foreach (var (offset, chunk) in this._chunks) {
      if (output.Position != offset)
        throw new InvalidDataException("Legend Q packet copy has missing or overlapping chunks.");
      output.Write(chunk.Span);
    }

    output.Write(new byte[] { 0xff, 0xff, 0, 0, 0, 0 });
    return output.ToArray();
  }
}

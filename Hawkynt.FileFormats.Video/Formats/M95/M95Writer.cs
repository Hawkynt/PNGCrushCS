using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.M95;

/// <summary>Remuxes complete original M95 sector blocks without inventing undocumented regions.</summary>
/// <remarks>New picture authoring is unsupported. No external oracle has verified the output.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class M95Writer : IVideoContainerWriter<M95Writer> {

  private readonly MemoryStream _output = new();
  private readonly List<CodedPacket> _pending = [];
  private readonly MediaStreamInfo _video;
  private readonly MediaStreamInfo? _audio;
  private int _blocks;
  private long _frames;
  private long _samples;
  private bool _hasAudio;
  private bool _finished;

  private M95Writer(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(M95Container.VideoCodec))
      throw new NotSupportedException("M95 requires original M95 picture packets on stream zero, with optional embedded WAVE audio.");
    this._video = streams[0];
    if (this._video.Width != 320 || this._video.Height != 192 || this._video.TimeBase.IsKnown || this._video.FrameRate.IsKnown)
      throw new NotSupportedException("M95 remux requires the documented 320x192 geometry and original implicit picture timing.");

    if (streams.Count == 2) {
      this._audio = streams[1];
      if (this._audio.Index != 1 || this._audio.Kind != MediaStreamKind.Audio || this._audio.CodecPrivateData.Length < 16)
        throw new NotSupportedException("M95 stream one must be the original WAVE audio stream.");
    }

    this._output.SetLength(M95Container.IndexSize);
    this._output.Position = M95Container.IndexSize;
  }

  public static bool SupportsPacketCodecPrivateData => true;

  public static string PrimaryExtension => ".m95";
  public static string[] FileExtensions => [".m95"];

  public static M95Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null || metadata.EncodedBy != null
        || metadata.CreationTime != null || metadata.Duration != null || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0)
      throw new NotSupportedException("M95 has no documented representation for general movie metadata.");
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The M95 writer has already been finished.");
    if (packet.StreamIndex != 0 && (packet.StreamIndex != 1 || this._audio == null))
      throw new NotSupportedException($"M95 cannot carry packet stream {packet.StreamIndex}.");

    var startsBlock = packet.StreamIndex == 0 && packet.ContainerPrivateData.Length >= M95Container.SectorSize;
    if (startsBlock)
      this._FlushBlock();
    else if (this._pending.Count == 0)
      throw new NotSupportedException("M95 requires an original sector block template; new picture authoring is unsupported.");

    if (this._pending.Count >= M95Container.MaximumPictures + 1)
      throw new InvalidDataException("M95 has too many packets in one sector block.");
    this._pending.Add(packet);
  }

  private void _FlushBlock() {
    if (this._pending.Count == 0)
      return;

    var template = this._pending[0].ContainerPrivateData;
    var pictures = this._pending.Count(p => p.StreamIndex == 0);
    if (pictures is < 1 or > M95Container.MaximumPictures || template.Length % M95Container.SectorSize != 0
        || template.Length / M95Container.SectorSize is < 1 or > byte.MaxValue)
      throw new InvalidDataException("Invalid M95 original sector block template.");

    // Reparse the template and compare every supplied packet before accepting its opaque bytes.
    // The writer cannot silently drop a changed palette, audio packet or picture.
    var expected = M95Container.ReadBlockPackets(template, template.Length, pictures, this._frames, this._samples).ToArray();
    if (expected.Length != this._pending.Count)
      throw new InvalidDataException("M95 remux requires every packet of the original sector block.");

    for (var i = 0; i < expected.Length; ++i) {
      var a = expected[i];
      var b = this._pending[i];
      if (a.StreamIndex != b.StreamIndex || a.PresentationTimestamp != b.PresentationTimestamp
          || a.DecodeTimestamp != b.DecodeTimestamp || a.Duration != b.Duration || a.IsKeyFrame != b.IsKeyFrame
          || !a.Data.Span.SequenceEqual(b.Data.Span)
          || !a.ContainerPrivateData.Span.SequenceEqual(b.ContainerPrivateData.Span)
          || !a.CodecPrivateData.Span.SequenceEqual(b.CodecPrivateData.Span)
          || !a.Fragments.SequenceEqual(b.Fragments))
        throw new InvalidDataException("M95 cannot remux a changed, missing or reordered original block packet.");

      if (a.StreamIndex == 1) {
        if (this._audio == null || !this._audio.CodecPrivateData.Span.SequenceEqual(a.ContainerPrivateData.Span)
            || this._audio.Codec.Value != BinaryPrimitives.ReadUInt16LittleEndian(a.ContainerPrivateData.Span))
          throw new NotSupportedException("M95 WAVE format changes or mismatched stream declarations are unsupported.");

        this._hasAudio = true;
        this._samples += a.Duration ?? 0;
      }
    }

    var sector = this._output.Position / M95Container.SectorSize;
    if (this._blocks >= M95Container.IndexSize / 4 || sector > ushort.MaxValue)
      throw new InvalidDataException("M95 sector index capacity exceeded.");

    var index = this._output.GetBuffer().AsSpan(this._blocks * 4, 4);
    BinaryPrimitives.WriteUInt16LittleEndian(index, (ushort)sector);
    index[2] = (byte)(template.Length / M95Container.SectorSize);
    index[3] = (byte)pictures;
    this._output.Write(template.Span);
    ++this._blocks;
    this._frames += pictures;
    this._pending.Clear();
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The M95 writer has already been finished.");
    this._finished = true;
    this._FlushBlock();
    if (this._blocks == 0 || (this._audio != null && !this._hasAudio)
        || (this._video.DeclaredFrameCount is { } count && count != this._frames))
      throw new InvalidDataException("M95 remux is missing declared pictures or audio.");

    return this._output.ToArray();
  }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.M95;

/// <summary>Writes M95 movies: complete original sector blocks, or new blocks for encoded pictures.</summary>
/// <remarks>
/// Original blocks, recognised by the template their first picture packet carries, are copied with
/// every undocumented region intact. Pictures without a template, such as the output of the M95
/// video encoder, are laid out as the Cyberia 2 movies lay out theirs: blocks of up to seven
/// pictures starting at sector two, a 92-byte descriptor with the picture offsets and, for a block
/// in which the palette changes, the palette region after the pictures, each block padded to whole
/// 2048-byte sectors. A block holds one palette change, so a second change starts a new block.
/// New movies carry no audio.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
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
  private bool? _built;

  /// <summary>Pictures per new block, as in the original movies.</summary>
  private const int _BLOCK_PICTURES = 7;
  private const int _DESCRIPTOR = 92;
  private const int _PALETTE_OFFSET = 80;

  private M95Writer(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(M95Container.VideoCodec))
      throw new NotSupportedException("M95 requires original M95 picture packets on stream zero, with optional embedded WAVE audio.");
    this._video = streams[0];
    if (this._video.Width != 320 || this._video.Height != 192)
      throw new NotSupportedException("M95 requires the documented 320x192 geometry.");

    if (streams.Count == 2) {
      this._audio = streams[1];
      if (this._audio.Index != 1 || this._audio.Kind != MediaStreamKind.Audio || this._audio.CodecPrivateData.Length < 16)
        throw new NotSupportedException("M95 stream one must be the original WAVE audio stream.");
    }

    this._output.SetLength(M95Container.IndexSize);
    this._output.Position = M95Container.IndexSize;
  }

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
    this._built ??= packet.StreamIndex == 0 && !startsBlock;
    if (this._built.Value) {
      this._WriteNew(packet);
      return;
    }
    if (this._video.TimeBase.IsKnown || this._video.FrameRate.IsKnown)
      throw new NotSupportedException("M95 remux requires the original implicit picture timing.");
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

  private void _WriteNew(CodedPacket packet) {
    if (packet.StreamIndex != 0)
      throw new NotSupportedException("New M95 movies carry no audio.");
    var data = packet.Data.Span;
    if (data.IsEmpty || (data[0] & ~M95Container.PaletteFlag) != 0 || !packet.ContainerPrivateData.IsEmpty
        || ((data[0] & M95Container.PaletteFlag) != 0 && data.Length < 1 + 768 + 2) || data.Length < 3)
      throw new InvalidDataException("M95 picture packets are a flags byte, a coded picture and an optional palette.");
    var hasPalette = (data[0] & M95Container.PaletteFlag) != 0;
    if (this._pending.Count == _BLOCK_PICTURES
        || (hasPalette && this._pending.Exists(static p => (p.Data.Span[0] & M95Container.PaletteFlag) != 0)))
      this._FlushNew();
    this._pending.Add(packet);
  }

  private void _FlushNew() {
    if (this._pending.Count == 0)
      return;
    var block = new MemoryStream();
    block.SetLength(_DESCRIPTOR);
    block.Position = _DESCRIPTOR;
    var descriptor = new byte[_DESCRIPTOR];
    ReadOnlySpan<byte> palette = default;
    var paletteFrame = 0;
    for (var i = 0; i < this._pending.Count; ++i) {
      var data = this._pending[i].Data.Span;
      var hasPalette = (data[0] & M95Container.PaletteFlag) != 0;
      var picture = hasPalette ? data[1..^768] : data[1..];
      if (hasPalette) {
        palette = data[^768..];
        paletteFrame = i;
      }
      BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(i * 4), (uint)block.Position);
      block.Write(picture);
    }
    if (!palette.IsEmpty) {
      BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(_PALETTE_OFFSET), (uint)block.Position);
      block.WriteByte((byte)paletteFrame);
      block.Write(palette);
    }
    var sectors = (block.Length + M95Container.SectorSize - 1) / M95Container.SectorSize;
    if (sectors > byte.MaxValue)
      throw new InvalidDataException("An M95 block holds at most 255 sectors.");
    block.SetLength(sectors * M95Container.SectorSize);
    block.Position = 0;
    block.Write(descriptor);

    var sector = this._output.Position / M95Container.SectorSize;
    if (this._blocks >= M95Container.IndexSize / 4 || sector + sectors > ushort.MaxValue)
      throw new InvalidDataException("M95 sector index capacity exceeded.");
    var index = this._output.GetBuffer().AsSpan(this._blocks * 4, 4);
    BinaryPrimitives.WriteUInt16LittleEndian(index, (ushort)sector);
    index[2] = (byte)sectors;
    index[3] = (byte)this._pending.Count;
    block.WriteTo(this._output);
    ++this._blocks;
    this._frames += this._pending.Count;
    this._pending.Clear();
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The M95 writer has already been finished.");
    this._finished = true;
    if (this._built == true) {
      this._FlushNew();
      if (this._audio != null)
        throw new NotSupportedException("New M95 movies carry no audio.");
      return this._output.ToArray();
    }
    this._FlushBlock();
    if (this._blocks == 0 || (this._audio != null && !this._hasAudio)
        || (this._video.DeclaredFrameCount is { } count && count != this._frames))
      throw new InvalidDataException("M95 remux is missing declared pictures or audio.");

    return this._output.ToArray();
  }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.C93;

/// <summary>Packet-copy muxer for Cyberia's sector-indexed video.</summary>
public sealed class C93Writer : IVideoContainerWriter<C93Writer> {

  private readonly MemoryStream _output = new();
  private readonly MemoryStream _block = new();
  private readonly byte[] _index = new byte[C93Container.SectorSize];
  private readonly bool _hasAudio;
  private readonly C93Pcm? _pcm;
  private long _samples;
  private byte[]? _pending;
  private int _frames;
  private int _blockFrames;
  private int _blocks;
  private bool _finished;
  private bool _wroteAudio;

  private C93Writer(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2)
      throw new NotSupportedException("C93 carries one video stream and optionally one VOC audio stream.");
    var video = streams[0];
    if (video.Index != 0 || video.Kind != MediaStreamKind.Video || !video.Codec.EqualsIgnoringCase(C93Container.VideoTag)
        || video.Width != 320 || video.Height != 192 || video.TimeBase != C93Container.FrameTime)
      throw new NotSupportedException("C93 needs native 320×192 C93 video at 25/2 fps.");
    this._hasAudio = streams.Count == 2;
    if (this._hasAudio) {
      var audio = streams[1];
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio)
        throw new NotSupportedException("C93 audio must be stream 1.");
      if (audio.Codec == new CodecTag(1) && audio.SampleRate is > 0 and <= 1000000
          && audio.Channels is > 0 and <= 255 && audio.BitsPerSample is 8 or 16
          && audio.TimeBase == new Rational(1, audio.SampleRate))
        this._pcm = new C93Pcm(audio.SampleRate, audio.Channels, audio.BitsPerSample);
      else if (!audio.Codec.EqualsIgnoringCase(C93Container.AudioTag) || audio.TimeBase != C93Container.FrameTime)
        throw new NotSupportedException("C93 audio must be native PCM or opaque VOC chunks.");
    }

    this._output.SetLength(C93Container.SectorSize);
    this._output.Position = C93Container.SectorSize;
    this._ResetBlock();
  }

  public static string PrimaryExtension => ".c93";
  public static string[] FileExtensions => [".c93"];

  public static C93Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The C93 writer has finished.");
    if (packet.StreamIndex == 0) {
      if (this._pending != null)
        this._WriteFrame(default);
      _CheckTime(packet, this._frames);
      var data = packet.Data.Span;
      if (data.IsEmpty || (data[0] & ~3) != 0 || ((data[0] & 2) != 0) != (this._frames == 0))
        throw new InvalidDataException("C93 video packet has invalid flags.");
      var paletteLength = (data[0] & 1) != 0 ? 768 : 0;
      var videoLength = data.Length - 1 - paletteLength;
      if (videoLength < 0 || videoLength > ushort.MaxValue)
        throw new InvalidDataException("C93 video or palette length is invalid.");
      this._pending = packet.Data.ToArray();
      return;
    }

    if (packet.StreamIndex != 1 || !this._hasAudio || this._pending == null)
      throw new InvalidDataException("C93 VOC packet must immediately follow its video frame.");
    if (this._pcm is { } pcm) {
      _CheckTime(packet, this._samples);
      if (packet.Data.IsEmpty || packet.Data.Length % pcm.Alignment != 0)
        throw new InvalidDataException("C93 PCM packet is not sample aligned.");
      var duration = packet.Data.Length / pcm.Alignment;
      if (packet.Duration is { } stated && stated != duration)
        throw new InvalidDataException("C93 PCM duration does not match its sample count.");
      var original = packet.ContainerPrivateData;
      if (original.IsEmpty)
        original = C93Voc.Wrap(packet.Data.Span, pcm);
      if (original.Length > ushort.MaxValue
          || !C93Voc.TryPcm(original.Span, out var actual, out var offset, out var length)
          || actual != pcm || !original.Span.Slice(offset, length).SequenceEqual(packet.Data.Span))
        throw new InvalidDataException("C93 PCM packet and original VOC framing disagree.");
      this._WriteFrame(original.Span);
      this._samples += duration;
    } else {
      _CheckTime(packet, this._frames);
      if (packet.Data.IsEmpty || packet.Data.Length > ushort.MaxValue)
        throw new InvalidDataException("C93 VOC chunk length is invalid.");
      this._WriteFrame(packet.Data.Span);
    }

    this._wroteAudio = true;
  }

  private static void _CheckTime(CodedPacket packet, long frame) {
    if ((packet.PresentationTimestamp is { } pts && pts != frame)
        || (packet.DecodeTimestamp is { } dts && dts != frame))
      throw new InvalidDataException("C93 only supports consecutive native timestamps.");
  }

  private void _WriteFrame(ReadOnlySpan<byte> sound) {
    var data = this._pending!.AsSpan();
    var paletteLength = (data[0] & 1) != 0 ? 768 : 0;
    var videoLength = data.Length - 1 - paletteLength;
    var length = 6 + videoLength + paletteLength + sound.Length;
    if (this._blockFrames == 32 || this._block.Length + length > 255 * C93Container.SectorSize)
      this._FlushBlock();
    BinaryPrimitives.WriteUInt32LittleEndian(this._block.GetBuffer().AsSpan(this._blockFrames * 4), (uint)this._block.Position);
    this._WriteField(data.Slice(1, videoLength));
    this._WriteField(data.Slice(1 + videoLength, paletteLength));
    this._WriteField(sound);
    ++this._blockFrames;
    ++this._frames;
    this._pending = null;
  }

  private void _WriteField(ReadOnlySpan<byte> value) {
    Span<byte> length = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)value.Length);
    this._block.Write(length);
    this._block.Write(value);
  }

  private void _ResetBlock() {
    this._block.SetLength(0);
    this._block.SetLength(C93Container.OffsetTableSize);
    this._block.Position = C93Container.OffsetTableSize;
    this._blockFrames = 0;
  }

  private void _FlushBlock() {
    if (this._blockFrames == 0)
      return;
    var sector = this._output.Position / C93Container.SectorSize;
    if (this._blocks == 512 || sector > ushort.MaxValue)
      throw new InvalidDataException("C93 sector index capacity exceeded.");
    var sectors = (int)((this._block.Length + C93Container.SectorSize - 1) / C93Container.SectorSize);
    var entry = this._index.AsSpan(this._blocks * 4, 4);
    BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)sector);
    entry[2] = (byte)sectors;
    entry[3] = (byte)this._blockFrames;
    this._block.SetLength(sectors * C93Container.SectorSize);
    this._output.Write(this._block.GetBuffer().AsSpan(0, (int)this._block.Length));
    ++this._blocks;
    this._ResetBlock();
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The C93 writer has finished.");
    if (this._pending != null)
      this._WriteFrame(default);
    if (this._frames == 0 || (this._hasAudio && !this._wroteAudio))
      throw new InvalidDataException("C93 requires video frames and cannot declare an empty audio stream.");
    this._FlushBlock();
    this._finished = true;
    this._index.CopyTo(this._output.GetBuffer(), 0);
    return this._output.ToArray();
  }
}

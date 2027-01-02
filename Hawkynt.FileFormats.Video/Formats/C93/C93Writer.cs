using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.C93;

/// <summary>Writes Cyberia's sector-indexed films.</summary>
/// <remarks>
/// Pictures go into blocks of eleven, as in the films of the game, and into larger ones only where
/// a long film would otherwise need more blocks than the index holds. Sound read from a C93 film
/// stays with its picture as it was framed; other PCM sound is cut to the blocks and stored with
/// the first picture of each, or with all of them where it is too much for one sound field.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class C93Writer : IVideoContainerWriter<C93Writer> {

  private const int _MAX_BLOCKS = 512;
  private const int _MAX_BLOCK_BYTES = byte.MaxValue * C93Container.SectorSize;
  private const int _USUAL_BLOCK_PICTURES = 11;
  private const int _MAX_BLOCK_PICTURES = 32;

  /// <summary>The fewest pictures after which a picture with sound begins a block of its own.</summary>
  private const int _PICTURES_BEFORE_SOUND = 8;
  private const int _FIELD_LENGTHS = 3 * sizeof(ushort);
  private const int _PALETTE_BYTES = 768;

  private readonly record struct Picture(byte[] Packet, byte[] Sound) {
    internal int PaletteLength => (this.Packet[0] & 1) == 0 ? 0 : _PALETTE_BYTES;
    internal ReadOnlySpan<byte> Video => this.Packet.AsSpan(1, this.Packet.Length - 1 - this.PaletteLength);
    internal ReadOnlySpan<byte> Palette => this.Packet.AsSpan(this.Packet.Length - this.PaletteLength);
    internal int Length => _FIELD_LENGTHS + this.Packet.Length - 1 + this.Sound.Length;
  }

  private readonly List<Picture> _pictures = [];
  private readonly MemoryStream _loose = new();
  private readonly bool _hasAudio;
  private readonly C93Pcm? _pcm;
  private bool? _keepsFraming;
  private bool _takesSound;
  private long _samples;
  private bool _finished;

  private C93Writer(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2)
      throw new NotSupportedException("C93 carries one video stream and optionally one VOC audio stream.");
    var video = streams[0];
    if (video.Index != 0 || video.Kind != MediaStreamKind.Video || !video.Codec.EqualsIgnoringCase(C93Container.VideoTag)
        || video.Width != 320 || video.Height != 192 || video.TimeBase != C93Container.FrameTime)
      throw new NotSupportedException("C93 needs native 320×192 C93 video at 25/2 fps.");
    this._hasAudio = streams.Count == 2;
    if (!this._hasAudio)
      return;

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

  public static string PrimaryExtension => ".c93";
  public static string[] FileExtensions => [".c93"];

  public static C93Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The C93 writer has finished.");

    switch (packet.StreamIndex) {
      case 0:
        this._AddPicture(packet);
        break;
      case 1 when this._pcm is { } pcm:
        this._AddPcm(packet, pcm);
        break;
      case 1 when this._hasAudio:
        _CheckTime(packet, this._pictures.Count - 1);
        this._AttachSound(packet.Data.ToArray());
        break;
      default:
        throw new InvalidDataException($"C93 film has no stream {packet.StreamIndex}.");
    }
  }

  private void _AddPicture(CodedPacket packet) {
    _CheckTime(packet, this._pictures.Count);
    var picture = new Picture(packet.Data.ToArray(), []);
    if (picture.Packet.Length == 0 || (picture.Packet[0] & ~3) != 0 || ((picture.Packet[0] & 2) != 0) != (this._pictures.Count == 0))
      throw new InvalidDataException("C93 video packet has invalid flags.");
    if (picture.Packet.Length - 1 - picture.PaletteLength is < 0 or > ushort.MaxValue)
      throw new InvalidDataException("C93 video or palette length is invalid.");
    this._pictures.Add(picture);
    this._takesSound = true;
  }

  private void _AddPcm(CodedPacket packet, C93Pcm pcm) {
    _CheckTime(packet, this._samples);
    if (packet.Data.IsEmpty || packet.Data.Length % pcm.Alignment != 0)
      throw new InvalidDataException("C93 PCM packet is not sample aligned.");
    var duration = packet.Data.Length / pcm.Alignment;
    if (packet.Duration is { } stated && stated != duration)
      throw new InvalidDataException("C93 PCM duration does not match its sample count.");

    var framing = packet.ContainerPrivateData;
    var isFramed = C93Voc.IsVoc(framing.Span);
    if ((this._keepsFraming ??= isFramed) != isFramed)
      throw new InvalidDataException("C93 PCM packets with and without their VOC framing cannot be mixed.");

    if (isFramed) {
      if (!C93Voc.TryPcm(framing, out var actual, out var samples) || actual != pcm || !samples.Span.SequenceEqual(packet.Data.Span))
        throw new InvalidDataException("C93 PCM packet and original VOC framing disagree.");
      this._AttachSound(framing.ToArray());
    } else
      this._loose.Write(packet.Data.Span);
    this._samples += duration;
  }

  private void _AttachSound(byte[] voc) {
    if (!this._takesSound)
      throw new InvalidDataException("C93 VOC packet must immediately follow its video frame.");
    if (voc.Length is 0 or > ushort.MaxValue)
      throw new InvalidDataException("C93 VOC chunk length is invalid.");
    this._pictures[^1] = this._pictures[^1] with { Sound = voc };
    this._takesSound = false;
  }

  private static void _CheckTime(CodedPacket packet, long expected) {
    if ((packet.PresentationTimestamp is { } pts && pts != expected)
        || (packet.DecodeTimestamp is { } dts && dts != expected))
      throw new InvalidDataException("C93 only supports consecutive native timestamps.");
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The C93 writer has finished.");
    if (this._pictures.Count == 0 || (this._hasAudio && this._loose.Length == 0 && this._pictures.All(static p => p.Sound.Length == 0)))
      throw new InvalidDataException("C93 requires video frames and cannot declare an empty audio stream.");
    this._finished = true;

    var blocks = this._Partition();
    if (this._loose.Length != 0)
      this._SpreadSound(blocks);
    return this._Assemble(blocks);
  }

  /// <summary>Cuts the film into blocks, each given by its number of pictures.</summary>
  private List<int> _Partition() {
    for (var target = _USUAL_BLOCK_PICTURES; target <= _MAX_BLOCK_PICTURES; ++target)
      if (this._Partition(target) is { Count: <= _MAX_BLOCKS } blocks)
        return blocks;
    throw new NotSupportedException($"A C93 film has {_MAX_BLOCKS} blocks at most; these {this._pictures.Count} pictures need more.");
  }

  private List<int> _Partition(int target) {
    var blocks = new List<int>();
    var (count, length) = (0, C93Container.OffsetTableSize);
    for (var i = 0; i < this._pictures.Count; ++i) {
      var added = this._pictures[i].Length + this._LooseShare(i);
      if (added > _MAX_BLOCK_BYTES - C93Container.OffsetTableSize)
        throw new NotSupportedException("The sound of one picture does not fit a C93 block.");
      if (count == target || length + added > _MAX_BLOCK_BYTES || (count >= _PICTURES_BEFORE_SOUND && this._pictures[i].Sound.Length != 0)) {
        blocks.Add(count);
        (count, length) = (0, C93Container.OffsetTableSize);
      }
      ++count;
      length += added;
    }
    blocks.Add(count);
    return blocks;
  }

  // ------------------------------------------------------------------ sound that came without VOC framing

  /// <summary>The sample that plays when a picture appears; all that remains belongs to the last picture.</summary>
  private long _SampleAt(int picture) => picture == this._pictures.Count
    ? this._samples
    : Math.Min(this._samples, (long)picture * this._pcm!.Value.Rate * C93Container.FrameTime.Numerator / C93Container.FrameTime.Denominator);

  private int _LooseShare(int picture) => this._loose.Length == 0
    ? 0
    : checked((int)((this._SampleAt(picture + 1) - this._SampleAt(picture)) * this._pcm!.Value.Alignment) + C93Voc.MaxOverhead);

  private void _SpreadSound(List<int> blocks) {
    var pcm = this._pcm!.Value;
    var tolerated = (long)_USUAL_BLOCK_PICTURES * pcm.Rate * C93Container.FrameTime.Numerator / C93Container.FrameTime.Denominator;
    var played = (long)this._pictures.Count * pcm.Rate * C93Container.FrameTime.Numerator / C93Container.FrameTime.Denominator;
    if (Math.Abs(this._samples - played) > tolerated)
      throw new NotSupportedException(
        $"C93 plays {this._pictures.Count} pictures in {this._pictures.Count * 0.08:0.##} s, but their sound lasts {(double)this._samples / pcm.Rate:0.##} s.");

    var first = 0;
    foreach (var count in blocks) {
      if (!this._TryWrap(first, count, pcm))
        for (var i = first; i < first + count; ++i)
          if (!this._TryWrap(i, 1, pcm))
            throw new NotSupportedException("The sound of one picture does not fit a C93 sound field.");
      first += count;
    }
  }

  private bool _TryWrap(int picture, int count, C93Pcm pcm) {
    var from = this._SampleAt(picture) * pcm.Alignment;
    var length = this._SampleAt(picture + count) * pcm.Alignment - from;
    if (length > ushort.MaxValue - C93Voc.MaxOverhead)
      return false;
    if (length != 0)
      this._pictures[picture] = this._pictures[picture] with { Sound = C93Voc.Wrap(this._loose.GetBuffer().AsSpan((int)from, (int)length), pcm) };
    return true;
  }

  // ------------------------------------------------------------------ the file

  private byte[] _Assemble(List<int> blocks) {
    using var output = new MemoryStream();
    output.SetLength(C93Container.SectorSize);
    output.Position = C93Container.SectorSize;
    var index = new byte[C93Container.SectorSize];
    var picture = 0;
    for (var number = 0; number < blocks.Count; ++number) {
      var start = output.Position;
      var sector = start / C93Container.SectorSize;
      if (sector > ushort.MaxValue)
        throw new NotSupportedException($"A C93 film reaches {(long)ushort.MaxValue * C93Container.SectorSize} bytes at most; this one is larger.");

      var offsets = new byte[C93Container.OffsetTableSize];
      output.Write(offsets);
      for (var i = 0; i < blocks[number]; ++i) {
        BinaryPrimitives.WriteUInt32LittleEndian(offsets.AsSpan(i * 4), (uint)(output.Position - start));
        var current = this._pictures[picture++];
        _WriteField(output, current.Video);
        _WriteField(output, current.Palette);
        _WriteField(output, current.Sound);
      }

      var sectors = (int)((output.Position - start + C93Container.SectorSize - 1) / C93Container.SectorSize);
      var end = start + sectors * C93Container.SectorSize;
      output.SetLength(end);
      output.Position = start;
      output.Write(offsets);
      output.Position = end;

      var entry = index.AsSpan(number * 4, 4);
      BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)sector);
      entry[2] = (byte)sectors;
      entry[3] = (byte)blocks[number];
    }

    output.Position = 0;
    output.Write(index);
    return output.ToArray();
  }

  private static void _WriteField(Stream output, ReadOnlySpan<byte> value) {
    Span<byte> length = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)value.Length);
    output.Write(length);
    output.Write(value);
  }
}

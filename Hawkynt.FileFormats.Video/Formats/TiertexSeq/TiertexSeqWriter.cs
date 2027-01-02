using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Codecs.TiertexSeq;
using FileFormat.Core;
using static FileFormat.TiertexSeq.TiertexSeqContainer;

namespace FileFormat.TiertexSeq;

/// <summary>Writes Tiertex SEQ films from coded pictures and, where there is any, 16-bit mono sound of 22050 Hz.</summary>
/// <remarks>Picture data is placed as late as it can be, as in the films of the game. A silent film gets silence.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class TiertexSeqWriter : IVideoContainerWriter<TiertexSeqWriter> {

  /// <summary>A picture in the chunk that shows it, counted from the start of the file.</summary>
  private sealed record Picture(int Chunk, ReadOnlyMemory<byte> Packet, int DataAt, int? Wanted) {
    public int Length => this.Packet.Length - this.DataAt;
    public int FirstChunk { get; set; } = Chunk;
    public int Buffer { get; set; } = NoBuffer;
  }

  private readonly record struct Piece(Picture Picture, int At, int Length);

  private readonly TiertexSeqClock _clock;
  private readonly TiertexSeqClock _soundClock;
  private readonly bool _hasSound;
  private readonly bool _isLittleEndian;
  private readonly List<Picture> _pictures = [];
  private readonly MemoryStream _sound = new();
  private long _lastTime = -1;
  private long _lastDuration = 1;
  private bool _isFinished;

  private TiertexSeqWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || !TiertexSeqVideoDecoder.Accepts(streams[0]))
      throw new NotSupportedException("Tiertex SEQ needs one stream of its own pictures at index 0 and carries at most one sound stream after it.");

    TiertexSeqBlocks.CheckSize(streams[0]);
    this._clock = new(streams[0]);
    if (!this._clock.IsKnown)
      throw new NotSupportedException("Tiertex SEQ shows pictures at given times, but the stream states no time base or frame rate.");

    this._hasSound = streams.Count == 2;
    if (!this._hasSound)
      return;

    var sound = streams[1];
    var isBigEndian = sound.Codec.EqualsIgnoringCase(SoundTag) || sound.CodecId == "pcm_s16be";
    this._isLittleEndian = !isBigEndian && (sound.Codec == new CodecTag(1) || sound.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("sowt")) || sound.CodecId == "pcm_s16le");
    if (sound.Index != 1 || sound.Kind != MediaStreamKind.Audio || !isBigEndian && !this._isLittleEndian
        || sound.SampleRate != SampleRate || sound.Channels != 1 || sound.BitsPerSample is not (0 or 16))
      throw new NotSupportedException($"Tiertex SEQ sound is mono 16-bit PCM of {SampleRate} Hz at stream index 1.");

    this._soundClock = new(sound);
  }

  public static string PrimaryExtension => TiertexSeqContainer.PrimaryExtension;
  public static string[] FileExtensions => TiertexSeqContainer.FileExtensions;

  public static TiertexSeqWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (this._isFinished)
      throw new InvalidOperationException("The Tiertex SEQ film is already finished.");

    switch (packet.StreamIndex) {
      case 0: this._AddPicture(packet); break;
      case 1 when this._hasSound: this._AddSound(packet); break;
      default: throw new NotSupportedException($"Tiertex SEQ cannot carry stream {packet.StreamIndex}.");
    }
  }

  public byte[] Finish() {
    if (this._isFinished)
      throw new InvalidOperationException("The Tiertex SEQ film is already finished.");

    this._isFinished = true;
    const int first = LeadIn + 1;
    var end = this._pictures.Count == 0 ? first : Math.Max(this._pictures[^1].Chunk + 1, _ChunkOf(this._clock, this._lastTime + this._lastDuration));
    var chunks = (int)Math.Max(end, first + (this._sound.Length + SoundSize - 1) / SoundSize);

    var pieces = this._Place(chunks);
    var sizes = this._AssignBuffers();
    var file = new byte[chunks * ChunkSize];
    for (var i = 0; i < sizes.Count; ++i)
      _U16(file, BufferTableAt + 2 * i, sizes[i]);

    var next = 0;
    for (var i = 1; i < chunks; ++i) {
      var chunk = file.AsSpan(i * ChunkSize, ChunkSize);
      chunk.Slice(ShownAt, 1 + PiecesPerChunk).Fill(NoBuffer);
      var at = ChunkHeaderSize;
      if (i >= first) {
        _U16(chunk, SoundAt, at);
        this._CopySound(i - first, chunk.Slice(at, SoundSize));
        at += SoundSize;
      }

      if (next < this._pictures.Count && this._pictures[next].Chunk == i) {
        var picture = this._pictures[next++];
        chunk[ShownAt] = (byte)picture.Buffer;
        if (_HasPalette(picture)) {
          _U16(chunk, PaletteAt, at);
          picture.Packet.Span.Slice(1, TiertexSeqVideoDecoder.PaletteSize).CopyTo(chunk[at..]);
          at += TiertexSeqVideoDecoder.PaletteSize;
        }
      }

      for (var k = 0; k < (pieces[i]?.Count ?? 0); ++k) {
        var piece = pieces[i]![k];
        chunk[BuffersAt + k] = (byte)piece.Picture.Buffer;
        _U16(chunk, PiecesAt + 2 * k, at);
        piece.Picture.Packet.Span.Slice(piece.At, piece.Length).CopyTo(chunk[at..]);
        at += piece.Length;
      }

      _U16(chunk, PiecesAt + 2 * PiecesPerChunk, at);
    }

    return file;
  }

  private void _AddPicture(CodedPacket packet) {
    var time = packet.PresentationTimestamp ?? packet.DecodeTimestamp ?? this._lastTime + this._lastDuration;
    if (time < 0)
      throw new NotSupportedException("A Tiertex SEQ film starts at 0; it has no pictures before that.");

    var data = TiertexSeqVideoDecoder.PictureOf(packet.Data.Span);
    if (data.Length > ushort.MaxValue)
      throw new NotSupportedException($"A Tiertex SEQ picture has {ushort.MaxValue} bytes at most, not {data.Length}.");

    var chunk = _ChunkOf(this._clock, time);
    if (this._pictures.Count != 0 && chunk <= this._pictures[^1].Chunk)
      throw new NotSupportedException($"Tiertex SEQ shows at most {TiertexSeqClock.ChunksPerSecond} pictures a second, one after the other; two fall into the same 1/{TiertexSeqClock.ChunksPerSecond} s or go backward.");

    this._lastDuration = packet.Duration is > 0 and var stated && stated <= long.MaxValue - time
      ? stated
      : this._pictures.Count != 0 ? time - this._lastTime : 1;
    this._lastTime = time;
    this._pictures.Add(new(chunk, packet.Data, packet.Data.Length - data.Length, packet.ContainerPrivateData is { Length: 1 } kept ? kept.Span[0] : null));
  }

  private void _AddSound(CodedPacket packet) {
    if (packet.Data.Length % 2 != 0)
      throw new InvalidDataException("A packet of 16-bit sound has an odd number of bytes.");

    // Sound has no times of its own. What starts elsewhere than where the sound before it ends cannot be said.
    var place = this._sound.Length / SoundSize;
    if (this._soundClock.IsKnown && packet.PresentationTimestamp is { } time && (time < 0 || Math.Abs(this._soundClock.ChunkAt(time) - place) > 1))
      throw new NotSupportedException("Tiertex SEQ sound runs without gaps from the start of the film.");

    var bytes = packet.Data.ToArray();
    if (this._isLittleEndian)
      for (var i = 0; i < bytes.Length; i += 2)
        (bytes[i], bytes[i + 1]) = (bytes[i + 1], bytes[i]);
    this._sound.Write(bytes);
  }

  /// <summary>Cuts the pictures into pieces from the last one backward, each as close to the chunk that shows it as there is room. In a chunk the later picture comes first, as in the films of the game.</summary>
  private List<Piece>?[] _Place(int chunks) {
    var pieces = new List<Piece>?[chunks];
    var (chunk, room) = (chunks, 0);
    var shown = this._pictures.ToDictionary(static p => p.Chunk);

    void Enter(int number) {
      chunk = number;
      if (chunk == 0)
        throw new NotSupportedException("The pictures have more data than a Tiertex SEQ film can bring before they are shown.");

      room = ChunkSize - ChunkHeaderSize - (chunk > LeadIn ? SoundSize : 0)
        - (shown.TryGetValue(chunk, out var picture) && _HasPalette(picture) ? TiertexSeqVideoDecoder.PaletteSize : 0);
    }

    for (var i = this._pictures.Count - 1; i >= 0; --i) {
      var picture = this._pictures[i];
      if (picture.Length == 0)
        continue;
      if (picture.Chunk < chunk)
        Enter(picture.Chunk);

      for (var left = picture.Length; left > 0;) {
        if (room == 0 || pieces[chunk]?.Count == PiecesPerChunk) {
          Enter(chunk - 1);
          continue;
        }

        var length = Math.Min(left, room);
        (left, room) = (left - length, room - length);
        (pieces[chunk] ??= []).Add(new(picture, picture.DataAt + left, length));
        picture.FirstChunk = chunk;
      }
    }

    return pieces;
  }

  /// <summary>Gives each picture a buffer that no other uses meanwhile, the one it came with if that is free, and returns the size each buffer needs.</summary>
  private List<int> _AssignBuffers() {
    var sizes = new List<int>();
    Span<int> busyUntil = stackalloc int[MostBuffers];
    foreach (var picture in this._pictures) {
      if (picture.Length == 0)
        continue;

      var buffer = picture.Wanted is < MostBuffers and var wanted && busyUntil[wanted] < picture.FirstChunk ? wanted : 0;
      while (buffer < MostBuffers && busyUntil[buffer] >= picture.FirstChunk)
        ++buffer;
      if (buffer == MostBuffers)
        throw new NotSupportedException($"A Tiertex SEQ film has {MostBuffers} picture buffers; its big pictures follow each other too closely for that.");

      busyUntil[buffer] = picture.Chunk;
      picture.Buffer = buffer;
      while (sizes.Count <= buffer)
        sizes.Add(TiertexSeqBlocks.MethodBytes); // a zero would end the table
      sizes[buffer] = Math.Max(sizes[buffer], picture.Length);
    }

    if (sizes.Count == 0)
      sizes.Add(TiertexSeqBlocks.MethodBytes);
    return sizes;
  }

  private void _CopySound(int chunk, Span<byte> target) {
    var at = (long)chunk * SoundSize;
    if (at < this._sound.Length)
      this._sound.GetBuffer().AsSpan((int)at, (int)Math.Min(SoundSize, this._sound.Length - at)).CopyTo(target);
  }

  private static bool _HasPalette(Picture picture) => (picture.Packet.Span[0] & TiertexSeqVideoDecoder.HasPalette) != 0;

  private static int _ChunkOf(TiertexSeqClock clock, long time)
    => clock.ChunkAt(time) is var chunk && chunk < Array.MaxLength / ChunkSize - LeadIn - 1
      ? LeadIn + 1 + (int)chunk
      : throw new NotSupportedException("The Tiertex SEQ film exceeds the size of a managed array.");

  private static void _U16(Span<byte> data, int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data[at..], (ushort)value);
}

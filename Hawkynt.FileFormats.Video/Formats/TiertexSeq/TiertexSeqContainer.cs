using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Codecs.TiertexSeq;
using FileFormat.Core;

namespace FileFormat.TiertexSeq;

/// <summary>Tiertex SEQ films: chunks of 1/25 s, each with sound, perhaps a palette, and pieces of the pictures to come.</summary>
/// <remarks>
/// Converted from FFmpeg <c>libavformat/tiertexseq.c</c> (Gregory Montoir, 2006; LGPL-2.1-or-later);
/// see <c>SPEC.md</c> and <c>THIRD-PARTY-NOTICE.TiertexSeq.txt</c>.
/// </remarks>
[FormatMimeType("video/x-tiertex-seq")]
public sealed class TiertexSeqContainer : IVideoContainerReader<TiertexSeqContainer> {

  internal const int ChunkSize = 6144, ChunkHeaderSize = 16, LeadIn = 100;
  internal const int SampleRate = 22050, SamplesPerChunk = SampleRate / TiertexSeqClock.ChunksPerSecond, SoundSize = 2 * SamplesPerChunk;
  internal const int BufferTableAt = 256, MostBuffers = 30, NoBuffer = 255, PiecesPerChunk = 3;
  internal const int SoundAt = 0, PaletteAt = 2, ShownAt = 4, BuffersAt = 5, PiecesAt = 8;

  internal static readonly CodecTag SoundTag = CodecTag.FromCharacters("twos");

  private readonly record struct Piece(int At, int Length);

  private readonly record struct Picture(int Chunk, int PaletteAt, byte Buffer, Piece[] Pieces);

  private readonly ReadOnlyMemory<byte> _data;
  private readonly List<Picture> _pictures = [];

  /// <summary>Chunks after the lead-in that were read, and how many of them have sound: all but perhaps the last.</summary>
  private readonly int _length, _sounding;

  /// <summary>Where the sound of each chunk lies; it is the same place in every real film.</summary>
  private readonly List<int> _sounds = [];

  /// <summary>What is wrong with the chunk after the last one read, if anything.</summary>
  private readonly string? _damage;

  private TiertexSeqContainer(ReadOnlyMemory<byte> data) {
    Span<ushort> sizes = stackalloc ushort[MostBuffers];
    var count = _BufferSizes(data.Span, sizes);
    if (count == 0)
      throw new InvalidDataException("The first chunk of a Tiertex SEQ film is missing or holds something else than buffer sizes.");

    this._data = data;
    var buffers = new (List<Piece> Pieces, int Filled)[count];
    for (var i = 0; i < count; ++i)
      buffers[i] = ([], 0);

    for (var chunk = 1; ; ++chunk) {
      var at = (long)chunk * ChunkSize;
      if (at + ChunkSize > data.Length) {
        this._damage = at < data.Length ? "is cut off" : chunk <= LeadIn ? "is missing, before the film even starts" : null;
        break;
      }

      var header = data.Span.Slice((int)at, ChunkSize);
      this._damage = _DamageOf(header, count, chunk <= LeadIn);
      for (var i = 0; i < PiecesPerChunk && this._damage == null; ++i) {
        if (_PieceOf(header, i) is not { Length: > 0 } piece)
          continue;

        ref var buffer = ref buffers[header[BuffersAt + i]];
        buffer.Filled += piece.Length;
        buffer.Pieces.Add(piece with { At = (int)at + piece.At });
        if (buffer.Filled > sizes[header[BuffersAt + i]])
          this._damage = "puts more into a buffer than it holds";
      }

      if (this._damage != null)
        break;
      if (chunk <= LeadIn)
        continue;

      var palette = _U16(header, PaletteAt);
      Piece[] shown = [];
      if (header[ShownAt] != NoBuffer) {
        ref var buffer = ref buffers[header[ShownAt]];
        shown = [.. buffer.Pieces];
        buffer.Pieces.Clear();
        buffer.Filled = 0;
      }

      var sound = _U16(header, SoundAt);
      var isShowing = palette != 0 || shown.Length != 0;
      if (isShowing)
        this._pictures.Add(new(chunk - LeadIn - 1, palette == 0 ? 0 : (int)at + palette, header[ShownAt], shown));
      if (sound != 0 || isShowing)
        ++this._length;
      if (sound == 0)
        break; // the end of the film, whatever follows

      this._sounds.Add((int)at + sound);
    }

    this._sounding = this._sounds.Count;
  }

  public static string PrimaryExtension => ".seq";
  public static string[] FileExtensions => [".seq"];

  /// <summary>Nothing in the ordinary header names the format; see <see cref="MatchesExtendedProbe"/>.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;

  public static int ExtendedProbeLength => ChunkSize + ChunkHeaderSize;

  /// <summary>Asks for a first chunk of buffer sizes and nothing else, and a second one whose header makes sense.</summary>
  public static bool MatchesExtendedProbe(ReadOnlySpan<byte> probe, long length) {
    Span<ushort> sizes = stackalloc ushort[MostBuffers];
    return probe.Length >= ExtendedProbeLength && length > (1 + LeadIn) * (long)ChunkSize
      && _BufferSizes(probe, sizes) is > 0 and var count
      && _DamageOf(probe[ChunkSize..], count, isLeadIn: true) == null;
  }

  public static TiertexSeqContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static TiertexSeqContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static TiertexSeqContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(TiertexSeqContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [
      new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = TiertexSeqVideoDecoder.Tag, CodecId = TiertexSeqVideoDecoder.CodecId,
        Width = TiertexSeqBlocks.Width, Height = TiertexSeqBlocks.Height, BitsPerPixel = 8,
        TimeBase = new(1, TiertexSeqClock.ChunksPerSecond), FrameRate = container._AverageRate(), DeclaredFrameCount = container._pictures.Count,
      },
      new() {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = SoundTag, CodecId = "pcm_s16be",
        SampleRate = SampleRate, Channels = 1, BitsPerSample = 16, TimeBase = new(1, SampleRate),
      },
    ];
  }

  public static VideoMetadata Metadata(TiertexSeqContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() {
      Duration = TimeSpan.FromTicks(container._length * (TimeSpan.TicksPerSecond / TiertexSeqClock.ChunksPerSecond)),
      Streams = [new(0, MediaStreamKind.Video, TiertexSeqVideoDecoder.Tag), new(1, MediaStreamKind.Audio, SoundTag)],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(TiertexSeqContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk(null);
  }

  public static IEnumerable<CodedPacket> ReadPackets(TiertexSeqContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return streamIndex is 0 or 1 ? container._Walk(streamIndex) : [];
  }

  private IEnumerable<CodedPacket> _Walk(int? streamIndex) {
    for (int chunk = 0, next = 0; chunk < this._length; ++chunk) {
      if (next < this._pictures.Count && this._pictures[next].Chunk == chunk) {
        if (streamIndex is null or 0)
          yield return this._Packet(next);
        ++next;
      }

      if (streamIndex is null or 1 && chunk < this._sounding) {
        var time = (long)chunk * SamplesPerChunk;
        yield return new(1, this._data.Slice(this._sounds[chunk], SoundSize), time, time, SamplesPerChunk, true);
      }
    }

    if (this._damage != null)
      throw new InvalidDataException($"Chunk {this._length + LeadIn + 1} of the Tiertex SEQ film {this._damage}.");
  }

  private CodedPacket _Packet(int index) {
    var picture = this._pictures[index];
    using var data = new MemoryStream();
    data.WriteByte((byte)((picture.PaletteAt == 0 ? 0 : TiertexSeqVideoDecoder.HasPalette) | (picture.Pieces.Length == 0 ? 0 : TiertexSeqVideoDecoder.HasPicture)));
    if (picture.PaletteAt != 0)
      data.Write(this._data.Span.Slice(picture.PaletteAt, TiertexSeqVideoDecoder.PaletteSize));
    foreach (var (at, length) in picture.Pieces)
      data.Write(this._data.Span.Slice(at, length));

    var packet = data.ToArray();
    var isWhole = picture.Pieces.Length != 0 && data.Length >= 1 + TiertexSeqVideoDecoder.PaletteSize + TiertexSeqBlocks.MethodBytes;
    var end = index + 1 < this._pictures.Count ? this._pictures[index + 1].Chunk : this._length;
    return new(0, packet, picture.Chunk, picture.Chunk, end - picture.Chunk, index == 0 || isWhole && TiertexSeqVideoDecoder.StandsAlone(packet),
      ContainerPrivateData: picture.Pieces.Length == 0 ? default : new[] { picture.Buffer });
  }

  /// <summary>Pictures a second over the whole film; most films show each picture for 3 or 4 chunks in turn.</summary>
  private Rational _AverageRate() {
    if (this._pictures.Count == 0)
      return new(TiertexSeqClock.ChunksPerSecond, 1);

    var (pictures, chunks) = ((long)this._pictures.Count * TiertexSeqClock.ChunksPerSecond, (long)this._length);
    var (a, b) = (pictures, chunks);
    while (b != 0)
      (a, b) = (b, a % b);
    return new(pictures / a, chunks / a);
  }

  /// <summary>Reads the sizes of the picture buffers from a first chunk; 0 where it holds anything else.</summary>
  private static int _BufferSizes(ReadOnlySpan<byte> data, Span<ushort> sizes) {
    if (data.Length < ChunkSize || data[..BufferTableAt].ContainsAnyExcept((byte)0))
      return 0;

    var count = 0;
    while (count < MostBuffers && _U16(data, BufferTableAt + 2 * count) is > 0 and var size)
      sizes[count++] = size;

    return data[(BufferTableAt + 2 * count)..ChunkSize].ContainsAnyExcept((byte)0) ? 0 : count;
  }

  private static string? _DamageOf(ReadOnlySpan<byte> header, int buffers, bool isLeadIn) {
    var (sound, palette, shown) = (_U16(header, SoundAt), _U16(header, PaletteAt), header[ShownAt]);
    if (isLeadIn && (sound != 0 || palette != 0 || shown != NoBuffer))
      return "shows or plays something although it belongs to the lead-in";
    if (sound != 0 && (sound < ChunkHeaderSize || sound + SoundSize > ChunkSize))
      return "places its sound outside itself";
    if (palette != 0 && (palette < ChunkHeaderSize || palette + TiertexSeqVideoDecoder.PaletteSize > ChunkSize))
      return "places its palette outside itself";
    if (shown != NoBuffer && shown >= buffers)
      return $"shows buffer {shown}, which the film does not have";
    if (_U16(header, PiecesAt + 2 * PiecesPerChunk) > ChunkSize)
      return "ends its picture data outside itself";

    for (var i = 0; i < PiecesPerChunk; ++i) {
      if (_PieceOf(header, i) is not { } piece)
        continue;
      if (piece.At < ChunkHeaderSize || piece.Length <= 0)
        return "places picture data outside itself";
      if (header[BuffersAt + i] >= buffers)
        return $"fills buffer {header[BuffersAt + i]}, which the film does not have";
    }

    return null;
  }

  /// <summary>A piece of picture data, which ends where the next one starts.</summary>
  private static Piece? _PieceOf(ReadOnlySpan<byte> header, int index) {
    var at = _U16(header, PiecesAt + 2 * index);
    if (at == 0)
      return null;

    var next = index + 1;
    while (next < PiecesPerChunk && _U16(header, PiecesAt + 2 * next) == 0)
      ++next;
    return new(at, _U16(header, PiecesAt + 2 * next) - at);
  }

  private static ushort _U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
}

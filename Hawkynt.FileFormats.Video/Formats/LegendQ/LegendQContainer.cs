using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.LegendQ;

/// <summary>Legend Entertainment Q: paletted picture chunks and optional PCM audio.</summary>
/// <remarks>Preserves the original header and each chunk's position for packet-copy remuxing.
/// The compressed picture data is opaque; this container does not implement a picture decoder.</remarks>
[FormatMimeType("video/x-legend-q")]
public sealed class LegendQContainer : IVideoContainerReader<LegendQContainer> {

  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("QVID");
  internal static readonly CodecTag OpaqueAudioCodec = CodecTag.FromCharacters("QPCM");
  internal const int ChunkHeaderSize = 6;

  internal readonly record struct Header(int Length, int Width, int Height, int Pictures, int Fps);
  internal readonly record struct Chunk(ushort Kind, int Offset, int Length) {
    internal bool CompletesPicture => this.Kind is 2 or 3 or 4 or 11;
  }
  private readonly record struct Audio(int Rate, int Channels, int Bits) {
    internal int BlockAlign => this.Channels * this.Bits / 8;
  }

  private readonly ReadOnlyMemory<byte> _data;
  private readonly Header _header;
  private readonly bool _hasAudio;
  private readonly Audio _audio;

  private LegendQContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    this._header = ParseHeader(data.Span);

    // Stream geometry is independent of the lazy packet walk. Do not fail on a damaged tail
    // here: the enumerator reports that error after yielding the complete preceding pictures.
    for (var offset = this._header.Length; TryChunk(data.Span, offset, out var chunk); offset += chunk.Length) {
      if (chunk.Kind == 0xffff)
        break;
      if (chunk.Kind == 0)
        this._hasAudio = true;
      if (chunk.Kind != 8)
        continue;
      this._hasAudio = true;
      this._audio = _ReadWave(data.Span.Slice(offset + ChunkHeaderSize, chunk.Length - ChunkHeaderSize));
    }
  }

  public static string PrimaryExtension => ".q";
  public static string[] FileExtensions => [".q"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 3 && header[0] == 0x39 && header[1] == 0x68 && header[2] is 3 or 4 or 5 or 7 ? true : null;

  public static LegendQContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static LegendQContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static LegendQContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  internal static Header ParseHeader(ReadOnlySpan<byte> data) {
    if (MatchesSignature(data) != true)
      throw new NotSupportedException("Not a documented Legend Entertainment Q version (3, 4, 5 or 7).");

    var headerLength = data[2] == 3 ? 22 : 26;
    if (data.Length < headerLength)
      throw new InvalidDataException("Truncated Legend Q header.");

    var width = (int)BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    var height = (int)BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
    if (data[2] != 3) {
      width *= data[8];
      height *= data[9];
    }

    var pictures = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
    if (width is <= 0 or > 800 || height is <= 0 or > 600 || pictures == 0)
      throw new InvalidDataException("Invalid Legend Q picture geometry or count.");

    return new(headerLength, width, height, pictures, data[16] == 0 ? 5 : data[16]);
  }

  internal static bool TryChunk(ReadOnlySpan<byte> data, int offset, out Chunk chunk) {
    chunk = default;
    if (offset < 0 || offset > data.Length - ChunkHeaderSize)
      return false;

    var header = data[offset..];
    var kind = BinaryPrimitives.ReadUInt16LittleEndian(header);
    var size = kind is 6 or 7 or 0xffff ? 0u : BinaryPrimitives.ReadUInt32LittleEndian(header[2..]);
    if (size > (uint)(header.Length - ChunkHeaderSize))
      return false;

    chunk = new(kind, offset, ChunkHeaderSize + (int)size);
    return true;
  }

  private static Audio _ReadWave(ReadOnlySpan<byte> data) {
    if (data.Length < 44 || !data[..4].SequenceEqual("RIFF"u8)
        || !data[8..16].SequenceEqual("WAVEfmt "u8)
        || BinaryPrimitives.ReadUInt32LittleEndian(data[16..]) < 16
        || BinaryPrimitives.ReadUInt16LittleEndian(data[20..]) != 1)
      return default;

    var channels = BinaryPrimitives.ReadUInt16LittleEndian(data[22..]);
    var rate = BinaryPrimitives.ReadUInt32LittleEndian(data[24..]);
    var bits = BinaryPrimitives.ReadUInt16LittleEndian(data[34..]);
    var align = BinaryPrimitives.ReadUInt16LittleEndian(data[32..]);
    if (rate is 0 or > int.MaxValue || channels == 0 || bits is not (8 or 16) || align != channels * bits / 8)
      return default;

    return new((int)rate, channels, bits);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(LegendQContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var header = container._header;
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = VideoCodec,
      CodecId = "q",
      Width = header.Width,
      Height = header.Height,
      BitsPerPixel = 8,
      FrameRate = new(header.Fps, 1),
      TimeBase = new(1, header.Fps),
      DeclaredFrameCount = header.Pictures,
      CodecPrivateData = container._data[..22],
      ContainerPrivateData = container._data[..header.Length],
    };
    if (!container._hasAudio)
      return [video];

    var audio = container._audio;
    return [video, new() {
      Index = 1,
      Kind = MediaStreamKind.Audio,
      Codec = audio.Rate > 0 ? new CodecTag(1) : OpaqueAudioCodec,
      CodecId = audio.Bits switch { 8 => "pcm_u8", 16 => "pcm_s16le", _ => "q-audio" },
      SampleRate = audio.Rate,
      Channels = audio.Channels,
      BitsPerSample = audio.Bits,
      TimeBase = audio.Rate > 0 ? new Rational(1, audio.Rate) : Rational.Unknown,
    }];
  }

  public static VideoMetadata Metadata(LegendQContainer container) {
    var streams = Streams(container);
    var declared = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      declared[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = declared };
  }

  public static IEnumerable<CodedPacket> ReadPackets(LegendQContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._ReadPackets();
  }

  private IEnumerable<CodedPacket> _ReadPackets() {
    var pending = new List<Chunk>();
    long picture = 0;
    long samples = 0;
    var offset = this._header.Length;
    var fieldPending = false;
    while (TryChunk(this._data.Span, offset, out var chunk)) {
      offset += chunk.Length;
      if (chunk.Kind == 0xffff) {
        if (fieldPending)
          throw new InvalidDataException("Legend Q interlaced picture is missing its second field.");
        if (pending.Count != 0)
          yield return this._VideoPacket(pending, null);
        yield break;
      }

      if (chunk.Kind == 0) {
        var payload = this._data.Slice(chunk.Offset + ChunkHeaderSize, chunk.Length - ChunkHeaderSize);
        var align = this._audio.BlockAlign;
        if (align > 0 && payload.Length % align != 0)
          throw new InvalidDataException("Legend Q PCM chunk ends inside a sample frame.");
        long? duration = align > 0 ? payload.Length / align : null;
        yield return new(1, payload, duration.HasValue ? samples : null, duration.HasValue ? samples : null,
          duration, true, ContainerPrivateData: _Offsets([chunk]));
        samples += duration ?? 0;
        continue;
      }

      pending.Add(chunk);
      if (chunk.Kind == 9)
        fieldPending = true;
      if (!chunk.CompletesPicture)
        continue;

      fieldPending = false;
      yield return this._VideoPacket(pending, picture++);
      pending.Clear();
    }

    throw new InvalidDataException("Legend Q chunk header or payload is truncated, or the end marker is missing.");
  }

  private CodedPacket _VideoPacket(List<Chunk> chunks, long? picture) {
    var length = 0;
    foreach (var chunk in chunks)
      length += chunk.Length;

    ReadOnlyMemory<byte> data;
    if (chunks[^1].Offset + chunks[^1].Length - chunks[0].Offset == length)
      data = this._data.Slice(chunks[0].Offset, length);
    else {
      var joined = new byte[length];
      var position = 0;
      foreach (var chunk in chunks) {
        this._data.Span.Slice(chunk.Offset, chunk.Length).CopyTo(joined.AsSpan(position));
        position += chunk.Length;
      }
      data = joined;
    }

    return new(0, data, picture, picture, picture.HasValue ? 1 : 0, picture == 0,
      ContainerPrivateData: _Offsets(chunks));
  }

  private static byte[] _Offsets(IReadOnlyList<Chunk> chunks) {
    var result = new byte[checked(chunks.Count * 4)];
    for (var i = 0; i < chunks.Count; ++i)
      BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(i * 4), chunks[i].Offset);
    return result;
  }
}

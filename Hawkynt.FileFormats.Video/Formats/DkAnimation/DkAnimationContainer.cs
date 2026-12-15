using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DkAnimation;

/// <summary>Demuxes background-dependent DK Multimedia animation and interleaved WAVE audio.</summary>
[FormatMimeType("video/x-dkanim")]
[FormatDetectionPriority(10)]
public sealed class DkAnimationContainer : IVideoContainerReader<DkAnimationContainer> {

  private const int _WAVE_OFFSET = 14;
  private const int _CHUNK_HEADER_SIZE = 28;
  private readonly ReadOnlyMemory<byte> _data;
  private readonly ReadOnlyMemory<byte> _background;
  private readonly int _firstChunk;

  private DkAnimationContainer(ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> background, int firstChunk) {
    this._data = data;
    this._background = background;
    this._firstChunk = firstChunk;
  }

  public static string PrimaryExtension => ".ani";
  public static string[] FileExtensions => [".ani"];

  /// <summary>The header's advisory chunk count, not the number of complete packets.</summary>
  public int DeclaredChunkCount => _Word(this._data.Span, 2);

  /// <summary>The multiplier for the animation's image lead-in.</summary>
  public int ImageOffsetMultiplier => _Word(this._data.Span, 8);

  /// <summary>The physical chunk cadence in chunks per second.</summary>
  public int ChunkRate => _Word(this._data.Span, 6);

  /// <summary>Complete WAVE format description, including any codec-specific extension.</summary>
  public ReadOnlyMemory<byte> WaveFormat => this._data[_WAVE_OFFSET..this._firstChunk];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < _WAVE_OFFSET || _Word(header, 0) != 1 || _Word(header, 6) == 0)
      return false;

    var size = _Word(header, 10);
    var first = _WAVE_OFFSET + size;
    return size >= 16 && first <= header.Length - _CHUNK_HEADER_SIZE
      && _Word(header, first) == 1
      && header.Slice(first + 22, 6).SequenceEqual("funky!"u8);
  }

  public static DkAnimationContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static DkAnimationContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromBytes(data, ReadOnlyMemory<byte>.Empty);
  }

  /// <summary>Opens an ANI with its explicitly supplied external background image, retained verbatim.</summary>
  public static DkAnimationContainer FromBytes(byte[] data, ReadOnlyMemory<byte> background) {
    ArgumentNullException.ThrowIfNull(data);
    if (MatchesSignature(data) != true)
      throw new InvalidDataException("DK Animation has an invalid or truncated header or first funky! marker.");

    var first = _WAVE_OFFSET + _Word(data, 10);
    var wave = data.AsSpan(_WAVE_OFFSET, first - _WAVE_OFFSET);
    var sampleRate = _Dword(wave, 4);
    if (_Word(wave, 2) == 0 || sampleRate is 0 or > int.MaxValue
        || _Word(wave, 12) == 0 || _Word(wave, 14) == 0)
      throw new InvalidDataException("DK Animation has invalid WAVE stream geometry.");

    return new(data, background, first);
  }

  public static DkAnimationContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(DkAnimationContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var wave = container.WaveFormat.Span;
    var format = _Word(wave, 0);
    var clock = new Rational(1, container.ChunkRate);
    return [
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("DKAN"),
        CodecId = "dkanim",
        TimeBase = clock,
        FrameRate = new(container.ChunkRate, 1),
        DeclaredFrameCount = container.DeclaredChunkCount,
        BitsPerPixel = 8,
        CodecPrivateData = container._background,
        ContainerPrivateData = container._data[.._WAVE_OFFSET],
      },
      new() {
        Index = 1,
        Kind = MediaStreamKind.Audio,
        Codec = new(format),
        CodecId = format switch { 1 => "pcm", 2 => "adpcm_ms", _ => $"wave:{format:X4}" },
        SampleRate = (int)_Dword(wave, 4),
        Channels = _Word(wave, 2),
        BitsPerSample = _Word(wave, 14),
        TimeBase = clock,
        CodecPrivateData = container.WaveFormat,
      },
    ];
  }

  public static IEnumerable<CodedPacket> ReadPackets(DkAnimationContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var offset = container._firstChunk;
    long tick = 0;
    while (offset < data.Length) {
      if (offset > data.Length - _CHUNK_HEADER_SIZE)
        throw new InvalidDataException($"Truncated DK Animation chunk header at byte {offset}.");

      var header = data.Span.Slice(offset, _CHUNK_HEADER_SIZE);
      if (_Word(header, 0) != 1 || !header.Slice(22, 6).SequenceEqual("funky!"u8))
        throw new InvalidDataException($"Invalid DK Animation chunk marker at byte {offset}.");

      var audioLength = _Dword(header, 2);
      var imageLength = _Dword(header, 18);
      var payload = offset + _CHUNK_HEADER_SIZE;
      if ((long)audioLength + imageLength > data.Length - payload)
        throw new InvalidDataException($"Truncated DK Animation chunk payload at byte {offset}.");

      if (audioLength != 0)
        yield return new(1, data.Slice(payload, (int)audioLength), tick, tick, 1);

      yield return new(0, data.Slice(payload + (int)audioLength, (int)imageLength), tick, tick, 1,
        ContainerPrivateData: data.Slice(offset + 6, 12));

      offset = payload + (int)audioLength + (int)imageLength;
      ++tick;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(DkAnimationContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(DkAnimationContainer container) {
    var streams = Streams(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, streams[0].Codec), new(1, MediaStreamKind.Audio, streams[1].Codec)] };
  }

  private static ushort _Word(ReadOnlySpan<byte> bytes, int offset)
    => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);

  private static uint _Dword(ReadOnlySpan<byte> bytes, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
}

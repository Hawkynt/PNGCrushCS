using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CreativeCmv;

/// <summary>Creative ZEN MX: a WAVE file followed by fixed-size stacked JPEG chunks.</summary>
/// <remarks>Read-only, version 001.000, from the community CMV description at
/// https://wiki.multimedia.cx/index.php?title=CMV&amp;oldid=13693. No independent device file was verified.</remarks>
[FormatMimeType("video/x-creative-cmv")]
public sealed class CreativeCmvContainer : IVideoContainerReader<CreativeCmvContainer> {

  private const int _HEADER_SIZE = 51;
  private static readonly CodecTag _VIDEO_CODEC = CodecTag.FromCharacters("ZCMV");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly ReadOnlyMemory<byte> _audio;
  private readonly MediaStreamInfo[] _streams;
  private readonly int _videoStart;
  private readonly int _chunkSize;
  private readonly int _framesPerChunk;
  private readonly int _frameCount;
  private readonly int _audioBlock;
  private readonly int _samplesPerBlock;
  private readonly long _audioSamples;

  private CreativeCmvContainer(ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> audio, MediaStreamInfo[] streams,
    int videoStart, int chunkSize, int framesPerChunk, int frameCount, int audioBlock, int samplesPerBlock, long audioSamples) {
    this._data = data;
    this._audio = audio;
    this._streams = streams;
    this._videoStart = videoStart;
    this._chunkSize = chunkSize;
    this._framesPerChunk = framesPerChunk;
    this._frameCount = frameCount;
    this._audioBlock = audioBlock;
    this._samplesPerBlock = samplesPerBlock;
    this._audioSamples = audioSamples;
  }

  public static string PrimaryExtension => ".cmv";
  public static string[] FileExtensions => [".cmv"];

  // The magic follows the complete WAVE, potentially many megabytes beyond the probe window.
  internal static bool TryGetVideoOffset(ReadOnlySpan<byte> prefix, out long offset) {
    offset = 0;
    if (prefix.Length < 12 || !prefix[..4].SequenceEqual("RIFF"u8) || !prefix.Slice(8, 4).SequenceEqual("WAVE"u8))
      return false;
    var size = BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..]);
    if (size < 4 || (size & 1) != 0)
      return false;
    offset = 8L + size;
    return true;
  }

  internal static bool HasVideoSignature(ReadOnlySpan<byte> header)
    => header.Length >= 9 && header[..9].SequenceEqual("CMV001000"u8);

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => TryGetVideoOffset(header, out var offset) && offset <= header.Length - 9
      && HasVideoSignature(header[(int)offset..]);

  public static CreativeCmvContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static CreativeCmvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static CreativeCmvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private static CreativeCmvContainer _Open(ReadOnlyMemory<byte> data) {
    var bytes = data.Span;
    if (!TryGetVideoOffset(bytes, out var offset) || offset > bytes.Length - _HEADER_SIZE)
      throw new InvalidDataException("Creative CMV has no complete WAVE and video header.");
    var videoAt = (int)offset;
    var header = bytes.Slice(videoAt, _HEADER_SIZE);
    if (!HasVideoSignature(header))
      throw new NotSupportedException("Creative CMV requires the CMV 001.000 video header.");

    var width = CreativeCmvLayout.ReadUInt24(header[9..]);
    var height = CreativeCmvLayout.ReadUInt24(header[12..]);
    var alignX = CreativeCmvLayout.ReadUInt24(header[15..]);
    var alignY = CreativeCmvLayout.ReadUInt24(header[18..]);
    var chunkSize = CreativeCmvLayout.ReadUInt24(header[21..]);
    var framesPerChunk = CreativeCmvLayout.ReadUInt24(header[24..]);
    var frameCount = CreativeCmvLayout.ReadUInt24(header[27..]);
    var fps = CreativeCmvLayout.ReadUInt24(header[36..]);
    if (width == 0 || height == 0 || alignX == 0 || alignY == 0 || chunkSize < 7
        || framesPerChunk == 0 || frameCount == 0 || fps == 0)
      throw new InvalidDataException("Creative CMV has invalid picture geometry, chunk size or timing.");

    // A JPEG has 16-bit dimensions. Check the stack using wide arithmetic before any decode.
    var paddedWidth = CreativeCmvLayout.RoundUp(width, alignX);
    var paddedHeight = CreativeCmvLayout.RoundUp(height, alignY);
    var stackHeight = paddedHeight * framesPerChunk;
    if (paddedWidth > ushort.MaxValue || stackHeight > ushort.MaxValue || paddedWidth * stackHeight > 16_777_216)
      throw new NotSupportedException("Creative CMV JPEG stack exceeds supported dimensions.");

    ReadOnlyMemory<byte> fmt = default, audio = default;
    var foundData = false;
    uint? fact = null;

    // The AVI scanner deliberately recovers truncated RIFF elements. Here a broken length could
    // obscure the video boundary, so validate the declared sizes instead of recovering.
    for (var at = 12; at < videoAt;) {
      if (videoAt - at < 8)
        throw new InvalidDataException("Creative CMV has a truncated WAVE chunk header.");
      var id = bytes.Slice(at, 4);
      var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 4)..]);
      var end = at + 8L + length + (length & 1);
      if (end > videoAt)
        throw new InvalidDataException("Creative CMV WAVE chunk extends beyond RIFF.");
      var payload = data.Slice(at + 8, (int)length);
      if (id.SequenceEqual("fmt "u8)) {
        if (!fmt.IsEmpty || payload.Length < 20)
          throw new InvalidDataException("Creative CMV has a duplicate or incomplete WAVE format.");
        fmt = payload;
      } else if (id.SequenceEqual("data"u8)) {
        if (foundData)
          throw new InvalidDataException("Creative CMV has multiple WAVE data chunks.");
        audio = payload;
        foundData = true;
      } else if (id.SequenceEqual("fact"u8)) {
        if (fact.HasValue || payload.Length < 4)
          throw new InvalidDataException("Creative CMV has a duplicate or incomplete WAVE fact chunk.");
        fact = BinaryPrimitives.ReadUInt32LittleEndian(payload.Span);
      }
      at = (int)end;
    }

    if (fmt.IsEmpty || !foundData)
      throw new InvalidDataException("Creative CMV is missing WAVE fmt or data.");
    var format = fmt.Span;
    var tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
    var channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
    var sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(format[4..]);
    var block = BinaryPrimitives.ReadUInt16LittleEndian(format[12..]);
    var bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
    var extra = BinaryPrimitives.ReadUInt16LittleEndian(format[16..]);
    var samples = BinaryPrimitives.ReadUInt16LittleEndian(format[18..]);
    if (tag != 0x11 || channels != 2 || sampleRate != 24000 || bits != 4)
      throw new NotSupportedException($"Creative CMV WAVE format 0x{tag:X4}, {channels} channels, {sampleRate} Hz, {bits} bits is not the documented IMA ADPCM profile.");
    if (extra < 2 || extra > fmt.Length - 18 || block < 8 || (block - 8) % 8 != 0 || samples != block - 7
        || audio.Length % block != 0)
      throw new InvalidDataException("Creative CMV has invalid IMA ADPCM block alignment or format data.");
    var capacity = (long)(audio.Length / block) * samples;
    var audioSamples = fact.HasValue ? (long)fact.Value : capacity;
    if (audioSamples > capacity || (capacity > 0 && audioSamples <= capacity - samples))
      throw new InvalidDataException("Creative CMV WAVE fact count does not fit its ADPCM blocks.");

    // Alignment and the number of slots in a JPEG describe the coding, not the chunk framing.
    var configuration = new byte[9];
    header.Slice(15, 6).CopyTo(configuration);
    header.Slice(24, 3).CopyTo(configuration.AsSpan(6));
    MediaStreamInfo[] streams = [
      new() {
        Index = 0, Kind = MediaStreamKind.Audio, Codec = new(tag),
        SampleRate = (int)sampleRate, Channels = channels, BitsPerSample = bits,
        TimeBase = new(1, sampleRate), CodecPrivateData = fmt,
      },
      new() {
        Index = 1, Kind = MediaStreamKind.Video, Codec = _VIDEO_CODEC,
        Width = width, Height = height, FrameRate = new(fps, 1), TimeBase = new(1, fps),
        DeclaredFrameCount = frameCount, CodecPrivateData = configuration,
        ContainerPrivateData = data.Slice(videoAt, _HEADER_SIZE),
      },
    ];
    return new(data, audio, streams, videoAt + _HEADER_SIZE, chunkSize, framesPerChunk, frameCount, block, samples, audioSamples);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CreativeCmvContainer container) => container._streams;

  public static IEnumerable<CodedPacket> ReadPackets(CreativeCmvContainer container) {
    foreach (var packet in container._AudioPackets())
      yield return packet;
    foreach (var packet in container._VideoPackets())
      yield return packet;
  }

  public static IEnumerable<CodedPacket> ReadPackets(CreativeCmvContainer container, int streamIndex)
    => streamIndex switch { 0 => container._AudioPackets(), 1 => container._VideoPackets(), _ => [] };

  private IEnumerable<CodedPacket> _AudioPackets() {
    var timestamp = 0L;
    for (var at = 0; at < this._audio.Length; at += this._audioBlock) {
      var duration = Math.Min(this._samplesPerBlock, this._audioSamples - timestamp);
      yield return new(0, this._audio.Slice(at, this._audioBlock), timestamp, timestamp, duration, true);
      timestamp += duration;
    }
  }

  private IEnumerable<CodedPacket> _VideoPackets() {
    var at = this._videoStart;
    for (var frame = 0; frame < this._frameCount;) {
      if (this._chunkSize > this._data.Length - at)
        throw new InvalidDataException("Creative CMV has a truncated video chunk.");
      var chunk = this._data.Slice(at, this._chunkSize);
      var size = CreativeCmvLayout.ReadUInt24(chunk.Span);
      if (size < 4 || size > this._chunkSize - 3)
        throw new InvalidDataException("Creative CMV JPEG length exceeds its chunk.");
      var jpeg = chunk.Slice(3, size);
      if (jpeg.Span[0] != 0xFF || jpeg.Span[1] != 0xD8 || jpeg.Span[^2] != 0xFF || jpeg.Span[^1] != 0xD9)
        throw new InvalidDataException("Creative CMV chunk does not contain a complete JPEG.");
      if (chunk.Span[(3 + size)..].IndexOfAnyExcept((byte)0) >= 0)
        throw new InvalidDataException("Creative CMV chunk padding is not zero.");
      // One packet per visible picture, all sharing the chunk's JPEG: the decoder finds the slot
      // from the timestamp, so every consumer sees ordinary single-picture packets.
      var visible = Math.Min(this._framesPerChunk, this._frameCount - frame);
      for (var slot = 0; slot < visible; ++slot, ++frame)
        yield return new(1, jpeg, frame, frame, 1, true);
      at += this._chunkSize;
    }
    if (at != this._data.Length)
      throw new InvalidDataException("Creative CMV has trailing data beyond the declared video chunks.");
  }

  public static VideoMetadata Metadata(CreativeCmvContainer container) => new() {
    Duration = TimeSpan.FromSeconds((double)container._frameCount / container._streams[1].FrameRate.Numerator),
    Streams = [
      new(0, MediaStreamKind.Audio, container._streams[0].Codec),
      new(1, MediaStreamKind.Video, container._streams[1].Codec),
    ],
  };
}

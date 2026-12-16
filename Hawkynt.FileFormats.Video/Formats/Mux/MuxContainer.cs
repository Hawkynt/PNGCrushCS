using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mux;

/// <summary>Demultiplexes indexed Infogrames MUX movies without interpreting their coded pictures.</summary>
[FormatMimeType("video/x-infogrames-mux")]
public sealed class MuxContainer : IVideoContainerReader<MuxContainer> {

  private const int _FIXED_HEADER = 32;
  private const int _CHUNK_HEADER = 6;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("MUX ");
  internal static readonly CodecTag AudioCodec = new(1);

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _headerSize;
  private readonly int[] _offsets;
  private readonly int _width;
  private readonly int _height;
  private readonly int _sampleRate;

  private MuxContainer(ReadOnlyMemory<byte> data) {
    if (data.Length < _FIXED_HEADER)
      throw new InvalidDataException("Truncated MUX fixed header.");
    var header = data.Span;
    if (MatchesSignature(header) != true)
      throw new NotSupportedException("Missing Infogrames MUX 0xAA07 signature.");

    this._headerSize = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
    var count = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
    this._sampleRate = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
    this._width = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
    this._height = BinaryPrimitives.ReadUInt16LittleEndian(header[30..]);
    if (this._headerSize < _FIXED_HEADER + 4 || this._headerSize > data.Length
        || (this._headerSize - _FIXED_HEADER) % 4 != 0 || this._width == 0 || this._height == 0)
      throw new InvalidDataException("Invalid MUX header size or picture dimensions.");

    var offsets = new List<int>();
    var terminated = false;
    for (var at = _FIXED_HEADER; at < this._headerSize; at += 4) {
      var word = BinaryPrimitives.ReadUInt32LittleEndian(header[at..]);
      if (terminated) {
        if (word != 0)
          throw new InvalidDataException("Nonzero MUX index padding after the terminator.");
        continue;
      }

      if (word == uint.MaxValue) {
        terminated = true;
        continue;
      }

      var offset = (int)(word & 0x3FFFFFFF);
      if (offset < this._headerSize || (offsets.Count != 0 && offset <= offsets[^1]))
        throw new InvalidDataException("MUX index offsets overlap the header or are not increasing.");
      offsets.Add(offset);
    }

    if (!terminated || (count != offsets.Count && count != offsets.Count + 1)
        || offsets.Count == 0 || offsets[0] != this._headerSize)
      throw new InvalidDataException("MUX frame index has an invalid count, start or terminator.");

    this._offsets = offsets.ToArray();
    this._data = data;
  }

  /// <summary>The native MUX file extension.</summary>
  public static string PrimaryExtension => ".mux";
  public static string[] FileExtensions => [".mux"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(header) == 0xAA07 ? true : null;

  public static MuxContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static MuxContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static MuxContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MuxContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = VideoCodec,
      CodecId = "mux",
      Width = container._width,
      Height = container._height,
      BitsPerPixel = 8,
      DeclaredFrameCount = container._offsets.Length,
      ContainerPrivateData = container._data[..container._headerSize],
    };
    if (container._sampleRate == 0)
      return [video];

    return [video, new() {
      Index = 1,
      Kind = MediaStreamKind.Audio,
      Codec = AudioCodec,
      CodecId = "pcm_u8",
      SampleRate = container._sampleRate,
      Channels = 1,
      BitsPerSample = 8,
      TimeBase = new Rational(1, container._sampleRate),
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(MuxContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = container._headerSize;
    var nextOffset = 0;
    long frame = 0;
    long samples = 0;
    while (at < data.Length) {
      if (nextOffset < container._offsets.Length) {
        if (container._offsets[nextOffset] < at)
          throw new InvalidDataException("MUX frame index points inside a chunk.");
        if (container._offsets[nextOffset] == at)
          ++nextOffset;
      }

      if (data.Length - at < _CHUNK_HEADER)
        throw new InvalidDataException($"Truncated MUX chunk header at {at}.");
      var type = data.Span[at];
      var size = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(at + 2)..]);
      var payloadAt = at + _CHUNK_HEADER;
      if (size > data.Length - payloadAt)
        throw new InvalidDataException($"Truncated MUX chunk 0x{type:X2} at {at}.");

      var payload = data.Slice(payloadAt, (int)size);
      var privateData = data.Slice(at, 2);
      at = payloadAt + (int)size;
      if (nextOffset < container._offsets.Length && container._offsets[nextOffset] < at)
        throw new InvalidDataException("MUX frame index points inside a chunk.");

      switch (type) {
        case 0x06 or 0x07:
          if (container._sampleRate == 0)
            throw new InvalidDataException("MUX audio chunk has no declared sample rate.");
          yield return new(1, payload, samples, samples, size, ContainerPrivateData: privateData);
          samples += size;
          break;
        case 0x65 or 0x70:
          if (size != 768)
            throw new InvalidDataException("MUX RGB palette must contain 768 bytes.");
          yield return new(0, payload, frame, frame, 0, ContainerPrivateData: privateData);
          break;
        case 0x64 or 0x6F:
          if (size < 13)
            throw new InvalidDataException("MUX video chunk is missing its coding header.");
          yield return new(0, payload, frame, frame, 1, ContainerPrivateData: privateData);
          break;
        case 0x05:
          if (size != 2)
            throw new InvalidDataException("MUX frame sync must contain two bytes.");
          yield return new(0, payload, frame, frame, 0, ContainerPrivateData: privateData);
          ++frame;
          break;
        case 0x04:
          if (nextOffset != container._offsets.Length || at != data.Length)
            throw new InvalidDataException("MUX EOF does not agree with the index or file length.");
          yield return new(0, payload, frame, frame, 0, ContainerPrivateData: privateData);
          yield break;
        default:
          throw new NotSupportedException($"Unknown MUX chunk type 0x{type:X2}.");
      }
    }

    throw new InvalidDataException("MUX file ended without its EOF chunk.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(MuxContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(MuxContainer container) {
    var streams = Streams(container);
    var metadata = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      metadata[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = metadata };
  }
}

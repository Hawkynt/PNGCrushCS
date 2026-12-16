using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.AzMov;

/// <summary>Demultiplexes Intelligent Games MOV frame groups, not QuickTime atoms.</summary>
[FormatMimeType("video/x-azmov")]
[FormatMagicBytes([0x90, 0xEF, 0x12, 0xAB])]
public sealed class AzMovContainer : IVideoContainerReader<AzMovContainer> {
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("AZMV");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("raw ");
  internal const int MaximumGroupSize = 64 * 1024 * 1024;
  private readonly ReadOnlyMemory<byte> _data;

  private AzMovContainer(ReadOnlyMemory<byte> data) => this._data = data;

  public static string PrimaryExtension => ".mov";
  public static string[] FileExtensions => [".mov"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && _U32(header) == 0xAB12EF90 ? true : null;

  public static AzMovContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static AzMovContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < 30 || MatchesSignature(data) != true)
      throw new InvalidDataException("Invalid or truncated Intelligent Games MOV header.");
    if (_U16(data.AsSpan(8)) == 0 || _U16(data.AsSpan(10)) == 0)
      throw new InvalidDataException("Intelligent Games MOV dimensions must be positive.");
    return new(data);
  }

  public static AzMovContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(AzMovContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var header = container._data.Span;
    var rate = _U16(header[6..]);
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "azmov",
      Width = _U16(header[8..]), Height = _U16(header[10..]), BitsPerPixel = 8,
      DeclaredFrameCount = _U16(header[4..]),
      FrameRate = rate == 0 ? Rational.Unknown : new(rate, 1),
      TimeBase = rate == 0 ? Rational.Unknown : new(1, rate),
      ContainerPrivateData = container._data.Slice(12, 18),
    };
    return _HasAudio(container)
      ? [video, new() {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec,
        SampleRate = 22050, Channels = 1, BitsPerSample = 8, TimeBase = new(1, 22050),
      }]
      : [video];
  }

  // Audio has no file-header flag. Stop discovery at the first audio chunk.
  // The actual packet walk reports damage, leaving earlier complete groups available.
  private static bool _HasAudio(AzMovContainer container) {
    try {
      foreach (var group in _Groups(container))
        foreach (var chunk in Chunks(group.Payload))
          if (chunk.Type == 6)
            return true;
    } catch (InvalidDataException) {
    } catch (NotSupportedException) {
    }
    return false;
  }

  public static VideoMetadata Metadata(AzMovContainer container) {
    var streams = Streams(container);
    var declared = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      declared[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = declared };
  }

  public static IEnumerable<CodedPacket> ReadPackets(AzMovContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    long audioTimestamp = 0;
    var frame = 0;
    foreach (var group in _Groups(container)) {
      var hasAudio = false;
      var videoLength = 0;
      var intra = false;
      var palette = false;
      var predicted = false;
      // Validate the entire group before emitting any packet. No per-chunk table
      // is needed, even for groups consisting of many small chunks.
      foreach (var chunk in Chunks(group.Payload)) {
        if (chunk.Type == 6)
          hasAudio = true;
        else
          videoLength += chunk.Bytes.Length;
        intra |= chunk.Type == 1;
        palette |= chunk.Type == 4;
        predicted |= chunk.Type is 2 or 3 or 5;
      }

      var video = group.Payload;
      if (hasAudio) {
        var videoBytes = new byte[videoLength];
        var position = 0;
        foreach (var chunk in Chunks(group.Payload)) {
          if (chunk.Type == 6)
            continue;
          chunk.Bytes.Span.CopyTo(videoBytes.AsSpan(position));
          position += chunk.Bytes.Length;
        }
        video = videoBytes;
      }

      var privateData = new byte[4];
      group.Header.Span.Slice(4, 2).CopyTo(privateData);
      group.Header.Span.Slice(14, 2).CopyTo(privateData.AsSpan(2));
      yield return new(0, video, frame, frame, 1, intra && palette && !predicted, ContainerPrivateData: privateData);
      if (hasAudio) {
        var position = 0;
        foreach (var chunk in Chunks(group.Payload)) {
          if (chunk.Type != 6) {
            position += chunk.Bytes.Length;
            continue;
          }
          // Insertion point relative to non-audio bytes, followed by the original header.
          var info = new byte[20];
          BinaryPrimitives.WriteInt32LittleEndian(info, position);
          chunk.Bytes.Span[..16].CopyTo(info.AsSpan(4));
          var samples = chunk.Bytes[16..];
          yield return new(1, samples, audioTimestamp, audioTimestamp, samples.Length, true, ContainerPrivateData: info);
          audioTimestamp += samples.Length;
        }
      }
      ++frame;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(AzMovContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  private static IEnumerable<(ReadOnlyMemory<byte> Header, ReadOnlyMemory<byte> Payload)> _Groups(AzMovContainer container) {
    var data = container._data;
    var count = _U16(data.Span[4..]);
    var at = 30;
    for (var i = 0; i < count; ++i) {
      if (data.Length - at < 16)
        throw new InvalidDataException($"Truncated AZMOV group {i} header.");
      var header = data.Slice(at, 16);
      if (_U32(header.Span) != 0xEE9901CF)
        throw new InvalidDataException($"Invalid AZMOV group {i} signature.");
      var expanded = _U32(header.Span[6..]);
      var compressed = _U32(header.Span[10..]);
      var stored = compressed == 0 ? expanded : compressed;
      at += 16;
      if (expanded > MaximumGroupSize || stored > MaximumGroupSize || stored > data.Length - at)
        throw new InvalidDataException($"Invalid or truncated AZMOV group {i} size.");
      var payload = data.Slice(at, (int)stored);
      yield return (header, compressed == 0 ? payload : _Expand(payload.Span, (int)expanded));
      at += (int)stored;
    }
    if (at != data.Length)
      throw new InvalidDataException("Unexpected bytes after the declared AZMOV frame groups.");
  }

  internal static IEnumerable<(ushort Type, ReadOnlyMemory<byte> Bytes)> Chunks(ReadOnlyMemory<byte> group) {
    if (group.Length > MaximumGroupSize)
      throw new InvalidDataException("AZMOV frame group exceeds the supported size limit.");
    var at = 0;
    while (at < group.Length) {
      if (group.Length - at < 16 || _U32(group.Span[at..]) != 0x0123FEDC)
        throw new InvalidDataException("Invalid or truncated AZMOV chunk header.");
      var type = _U16(group.Span[(at + 4)..]);
      var length = _U32(group.Span[(at + 6)..]);
      if (length > group.Length - at - 16)
        throw new InvalidDataException($"Truncated AZMOV chunk {type}.");
      if (type is < 1 or > 6)
        throw new NotSupportedException($"AZMOV chunk type {type} is not documented.");
      var size = 16 + (int)length;
      yield return (type, group.Slice(at, size));
      at += size;
    }
  }

  private static byte[] _Expand(ReadOnlySpan<byte> packed, int expanded) {
    const int treeEnd = 2056;
    if (packed.Length < treeEnd || _U32(packed) != expanded)
      throw new InvalidDataException("Invalid AZMOV Huffman header or expanded length.");
    var root = _U32(packed[4..]);
    if (root > 511)
      throw new InvalidDataException("Invalid AZMOV Huffman root.");
    // Every byte below an internal root costs at least one bit, so a length beyond eight per
    // bitstream byte cannot be honest. A leaf root costs none and repeats one byte, which never
    // begins a chunk; left alone it turns a 2 KiB group into a 64 MiB allocation.
    if (expanded != 0 && (root < 256 || expanded > (packed.Length - treeEnd) * 8L))
      throw new InvalidDataException("AZMOV Huffman length exceeds what its bitstream can encode.");
    var output = new byte[expanded];
    var bitPosition = 0L;
    for (var i = 0; i < output.Length; ++i) {
      var node = root;
      var depth = 0;
      while (node >= 256) {
        if (node > 511 || ++depth > 256 || bitPosition >= (packed.Length - treeEnd) * 8L)
          throw new InvalidDataException("Invalid or truncated AZMOV Huffman tree/bitstream.");
        var bit = (packed[treeEnd + (int)(bitPosition >> 3)] >> (int)(bitPosition & 7)) & 1;
        ++bitPosition;
        node = _U16(packed[(8 + (int)node * 4 + bit * 2)..]);
      }
      output[i] = (byte)node;
    }
    return output;
  }

  private static ushort _U16(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16LittleEndian(data);
  private static uint _U32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32LittleEndian(data);
}

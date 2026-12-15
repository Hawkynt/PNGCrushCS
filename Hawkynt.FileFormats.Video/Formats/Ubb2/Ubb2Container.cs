using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Ubb2;

/// <summary>Demultiplexes Cryo UBB2 (HNM5) frame groups without decoding their contents.</summary>
[FormatMimeType("video/x-ubb2")]
public sealed class Ubb2Container : IVideoContainerReader<Ubb2Container> {

  internal const int HeaderSize = 64;
  internal const int MaximumGroupSize = 0xffffff;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("hnm5");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("HNDA");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _end;

  private Ubb2Container(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("UBB2 requires a complete 64-byte header with UBB2 magic.");

    var header = data.Span;
    if (BinaryPrimitives.ReadUInt16LittleEndian(header[8..]) == 0
        || BinaryPrimitives.ReadUInt16LittleEndian(header[10..]) == 0)
      throw new InvalidDataException("UBB2 dimensions must be positive.");

    var table = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
    if (table != 0 && table < HeaderSize)
      throw new InvalidDataException("UBB2 TAB offset overlaps the header.");

    this._data = data;
    this._end = table == 0 ? data.Length : (int)Math.Min(table, (uint)data.Length);
  }

  public static string PrimaryExtension => ".ubb";
  public static string[] FileExtensions => [".ubb"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..4].SequenceEqual("UBB2"u8);

  public static Ubb2Container FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static Ubb2Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static Ubb2Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Ubb2Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var header = container._data.Span;
    var audioChannels = container._ProbeAudioChannels();
    var hasAudio = audioChannels >= 0;
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = VideoCodec,
      Width = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]),
      Height = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]),
      BitsPerPixel = 8,
      TimeBase = hasAudio ? Rational.Unknown : new(2, 25),
      FrameRate = hasAudio ? Rational.Unknown : new(25, 2),
      DeclaredFrameCount = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]),
      ContainerPrivateData = container._data[..HeaderSize],
    };
    return hasAudio
      ? [video, new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec, SampleRate = 22050, Channels = audioChannels, BitsPerSample = audioChannels == 0 ? 0 : 16 }]
      : [video];
  }

  private int _ProbeAudioChannels() {
    // Headers can misstate audio presence. Scan child headers only, without allocating packet
    // descriptors; the actual packet walk reports damage encountered along the way.
    try {
      var span = this._data.Span;
      for (var at = HeaderSize; at < this._end;) {
        var size = _GroupSize(span[at..this._end]);
        if (size == 0)
          break;
        var limit = at + size;
        var channels = -1;
        for (var child = at + 4; child < limit;) {
          var chunk = span[child..limit];
          var length = _ChildSize(chunk);
          if (channels < 0 && StreamFor(chunk.Slice(4, 2)) == 1)
            channels = length < 8 + 512 ? 0 : length > 8 + 512 + 2646 ? 2 : 1;
          child += length;
        }
        if (channels >= 0)
          return channels;
        at = limit;
      }
    } catch (InvalidDataException) {
    } catch (NotSupportedException) {
    }

    return -1;
  }

  public static VideoMetadata Metadata(Ubb2Container container) {
    var streams = Streams(container);
    var metadata = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      metadata[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = metadata };
  }

  internal static int StreamFor(ReadOnlySpan<byte> tag) {
    if (tag.SequenceEqual("IV"u8) || tag.SequenceEqual("PL"u8))
      return 0;
    if (tag.SequenceEqual("SD"u8) || tag.SequenceEqual("DD"u8))
      return 1;
    throw new NotSupportedException($"UBB2 child tag 0x{Convert.ToHexString(tag)} is not supported.");
  }

  private static int _GroupSize(ReadOnlySpan<byte> group) {
    if (group.Length < 4)
      throw new InvalidDataException("Truncated UBB2 frame group header.");
    var size = (int)(BinaryPrimitives.ReadUInt32LittleEndian(group) & MaximumGroupSize);
    if (size != 0 && (size <= 4 || size > group.Length))
      throw new InvalidDataException("Invalid or truncated UBB2 frame group.");
    return size;
  }

  private static int _ChildSize(ReadOnlySpan<byte> child) {
    if (child.Length < 8)
      throw new InvalidDataException("Truncated UBB2 child header.");
    var size = BinaryPrimitives.ReadUInt32LittleEndian(child);
    if (size < 8 || size > (uint)child.Length)
      throw new InvalidDataException("UBB2 child size exceeds its frame group.");
    _ = StreamFor(child.Slice(4, 2));
    return (int)size;
  }

  public static IEnumerable<CodedPacket> ReadPackets(Ubb2Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var end = container._end;
    var at = HeaderSize;
    long group = 0;
    while (at < end) {
      var size = _GroupSize(data.Span[at..end]);
      if (size == 0)
        break;

      var limit = at + size;
      // Validate the entire group before exposing even its first child.
      for (var check = at + 4; check < limit;)
        check += _ChildSize(data.Span[check..limit]);

      var flags = data.Span[at + 3];
      for (var child = at + 4; child < limit;) {
        var length = _ChildSize(data.Span[child..limit]);
        var header = data.Span.Slice(child + 4, 4);
        var stream = StreamFor(header[..2]);
        byte[] framing = [flags, header[0], header[1], header[2], header[3]];
        yield return new(stream, data.Slice(child + 8, length - 8), group, group,
          ContainerPrivateData: framing);
        child += length;
      }
      at = limit;
      ++group;
    }

    var table = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[20..]);
    if (table > (uint)data.Length)
      throw new InvalidDataException("UBB2 TAB offset points beyond the file.");
    if (group < BinaryPrimitives.ReadUInt32LittleEndian(data.Span[16..]))
      throw new InvalidDataException("UBB2 ends before its declared frame count.");
  }
}

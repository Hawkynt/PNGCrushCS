using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Fst;

/// <summary>FutureVision's indexed Harvester movie container.</summary>
[FormatMagicBytes([0x32, 0x54, 0x53, 0x46])]
[FormatDetectionPriority(50)]
[FormatMimeType("video/x-fst")]
public sealed class FstContainer : IVideoContainerReader<FstContainer> {

  internal const int HeaderSize = 32;
  internal const int EntrySize = 6;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("FSTV");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("sowt");

  public required ReadOnlyMemory<byte> Data { get; init; }
  public required int Width { get; init; }
  public required int Height { get; init; }
  public required int FrameCount { get; init; }
  public required uint FrameRate { get; init; }
  public required int SampleRate { get; init; }

  public static string PrimaryExtension => ".fst";
  public static string[] FileExtensions => [".fst"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..4].SequenceEqual("2TSF"u8) ? true : null;

  public static FstContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static FstContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static FstContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return _Open(File.ReadAllBytes(file.FullName));
  }

  private static FstContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException("FST header is truncated.");
    var header = data.Span[..HeaderSize];
    if (MatchesSignature(header) != true)
      throw new NotSupportedException("The file does not begin with the FST 2TSF signature.");

    var width = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
    var height = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
    var count = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
    var fps = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
    var sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(header[24..]);
    var depth = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
    if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue || fps == 0)
      throw new InvalidDataException("FST dimensions and frame rate must be positive and representable.");
    if (count > (data.Length - HeaderSize) / EntrySize)
      throw new InvalidDataException("FST frame descriptor table is truncated.");
    if (sampleRate > int.MaxValue || (sampleRate != 0 && depth != 16))
      throw new NotSupportedException($"FST audio at {sampleRate} Hz with {depth} bits is not supported.");

    return new() {
      Data = data, Width = (int)width, Height = (int)height, FrameCount = (int)count,
      FrameRate = fps, SampleRate = (int)sampleRate,
    };
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(FstContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec,
      Width = container.Width, Height = container.Height, BitsPerPixel = 8,
      TimeBase = new(1, container.FrameRate), FrameRate = new(container.FrameRate, 1),
      DeclaredFrameCount = container.FrameCount, ContainerPrivateData = container.Data[..HeaderSize],
    };
    if (container.SampleRate == 0)
      return [video];

    return [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec, CodecId = "pcm_s16le",
      SampleRate = container.SampleRate, Channels = 1, BitsPerSample = 16,
      TimeBase = new(1, container.SampleRate),
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(FstContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container.Data;
    var at = HeaderSize + container.FrameCount * EntrySize;
    long samples = 0;
    for (var frame = 0; frame < container.FrameCount; ++frame) {
      var entry = data.Span.Slice(HeaderSize + frame * EntrySize, EntrySize);
      var videoSize = BinaryPrimitives.ReadUInt32LittleEndian(entry);
      var audioSize = BinaryPrimitives.ReadUInt16LittleEndian(entry[4..]);
      if (videoSize < 3 || (long)videoSize + audioSize > data.Length - at)
        throw new InvalidDataException($"FST frame {frame} has an invalid or truncated payload.");
      if (audioSize != 0 && (container.SampleRate == 0 || (audioSize & 1) != 0))
        throw new InvalidDataException($"FST frame {frame} has invalid mono PCM data.");

      yield return new(0, data.Slice(at, (int)videoSize), frame, frame, 1, IsKeyFrame: frame == 0);
      at += (int)videoSize;
      if (audioSize != 0) {
        var duration = audioSize / 2;
        yield return new(1, data.Slice(at, audioSize), samples, samples, duration, IsKeyFrame: true);
        samples += duration;
      }
      at += audioSize;
    }
    if (at != data.Length)
      throw new InvalidDataException("FST contains unindexed trailing bytes.");
  }

  public static VideoMetadata Metadata(FstContainer container) {
    var streams = Streams(container);
    var declared = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      declared[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = declared };
  }
}

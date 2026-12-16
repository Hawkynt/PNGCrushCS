using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mgif;

/// <summary>Gates of Skeldal's MGIF97 frame-block container.</summary>
[FormatMagicBytes([0x4D, 0x47, 0x49, 0x46, 0x39, 0x37])]
[FormatMimeType("video/x-mgif")]
[FormatDetectionPriority(10)]
public sealed class MgifContainer : IVideoContainerReader<MgifContainer> {

  internal const int HeaderSize = 595;
  internal const int Width = 320;
  internal const int Height = 180;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("mgif");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("MGIA");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly uint _blocks;
  private readonly int _channels;
  private readonly int _sampleRate;

  private MgifContainer(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Missing or truncated MGIF97 header.");
    this._data = data;
    this._blocks = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[9..]);
    this._channels = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[13..]);
    this._sampleRate = BinaryPrimitives.ReadInt32LittleEndian(data.Span[15..]);
  }

  public static string PrimaryExtension => ".mgf";
  public static string[] FileExtensions => [".mgf"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => header.StartsWith("MGIF97"u8) ? true : null;
  public static MgifContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());
  public static MgifContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MgifContainer container) {
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec,
      Width = Width, Height = Height, BitsPerPixel = 8,
      TimeBase = new(1, 20), FrameRate = new(20, 1),
      DeclaredFrameCount = container._blocks,
      ContainerPrivateData = container._data[..HeaderSize],
    };
    if (container._channels == 0 || container._sampleRate <= 0)
      return [video];

    return [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec,
      Channels = container._channels, SampleRate = container._sampleRate,
      BitsPerSample = 16, TimeBase = new(1, container._sampleRate),
      CodecPrivateData = container._data.Slice(19, 512),
    }];
  }

  public static VideoMetadata Metadata(MgifContainer container) {
    var streams = Streams(container);
    var declared = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      declared[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = declared };
  }

  internal static int Size(ReadOnlySpan<byte> header) => (int)(BinaryPrimitives.ReadUInt32LittleEndian(header) >> 8);

  /// <summary>Returns validated chunk windows, retaining their type and storage order.</summary>
  internal static IEnumerable<(byte Type, ReadOnlyMemory<byte> Data)> Chunks(ReadOnlyMemory<byte> block) {
    if (block.Length < 4 || Size(block.Span) != block.Length - 4)
      throw new InvalidDataException("Invalid MGIF block size.");
    var offset = 4;
    for (var i = 0; i < block.Span[0]; ++i) {
      if (block.Length - offset < 4)
        throw new InvalidDataException("Truncated MGIF chunk header.");
      var type = block.Span[offset];
      var size = Size(block.Span[offset..]);
      offset += 4;
      if (size > block.Length - offset)
        throw new InvalidDataException("Truncated MGIF chunk payload.");
      yield return (type, block.Slice(offset, size));
      offset += size;
    }
    if (offset != block.Length)
      throw new InvalidDataException("MGIF block size does not match its chunk count.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(MgifContainer container) {
    var data = container._data;
    var offset = HeaderSize;
    long samples = 0;
    for (long blockIndex = 0; blockIndex < container._blocks; ++blockIndex) {
      if (data.Length - offset < 4)
        throw new InvalidDataException("Truncated MGIF block header.");
      var length = Size(data.Span[offset..]) + 4;
      if (length > data.Length - offset)
        throw new InvalidDataException("Truncated MGIF block payload.");
      var block = data.Slice(offset, length);
      var palette = false;
      byte image = 0;
      // Validate the entire block before making any part of it observable.
      foreach (var (type, chunk) in Chunks(block)) {
        if (type == 3 && chunk.Length == 512)
          palette = true;
        if (type is 1 or 2 or 6)
          image = type;
        if (type == 4 && (container._channels == 0 || container._sampleRate <= 0 || chunk.Length % container._channels != 0))
          throw new InvalidDataException("MGIF sound chunk has no valid channel/sample-rate declaration or is not channel aligned.");
      }

      yield return new(0, block, blockIndex, blockIndex, 1, palette && image is 1 or 6);
      foreach (var (type, chunk) in Chunks(block)) {
        if (type != 4)
          continue;
        var count = chunk.Length / container._channels;
        yield return new(1, chunk, samples, samples, count);
        samples += count;
      }
      offset += length;
    }

    if (offset != data.Length)
      throw new InvalidDataException("Trailing data after the declared MGIF blocks.");
  }
}

/// <summary>Packet-copy muxer retaining the original MGIF framing and audio table.</summary>
[VerifiedBy(ConformanceOracle.None)] // Independent NihAV verification has not yet been performed.
public sealed class MgifWriter : IVideoContainerWriter<MgifWriter> {

  private readonly MemoryStream _output = new();
  private readonly Queue<ReadOnlyMemory<byte>> _audio = new();
  private readonly bool _hasAudio;
  private readonly int _channels;
  private uint _blocks;
  private bool _finished;

  private MgifWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(MgifContainer.VideoCodec)
        || streams[0].Width != MgifContainer.Width || streams[0].Height != MgifContainer.Height)
      throw new NotSupportedException("MGIF needs 320x180 MGIF video at stream 0.");
    var header = streams[0].ContainerPrivateData.Span;
    if (header.Length != MgifContainer.HeaderSize || MgifContainer.MatchesSignature(header) != true)
      throw new NotSupportedException("MGIF packet-copy mux requires the original MGIF97 header.");
    var channels = BinaryPrimitives.ReadUInt16LittleEndian(header[13..]);
    var rate = BinaryPrimitives.ReadInt32LittleEndian(header[15..]);
    this._hasAudio = channels != 0 && rate > 0;
    this._channels = channels;
    if (this._hasAudio != (streams.Count == 2) || (this._hasAudio &&
        (streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio ||
         !streams[1].Codec.EqualsIgnoringCase(MgifContainer.AudioCodec) ||
         streams[1].Channels != channels || streams[1].SampleRate != rate ||
         !streams[1].CodecPrivateData.Span.SequenceEqual(header.Slice(19, 512)))))
      throw new NotSupportedException("MGIF audio must match the original header and amplitude table.");
    this._output.Write(header);
  }

  public static string PrimaryExtension => ".mgf";
  public static string[] FileExtensions => [".mgf"];
  public static MgifWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    if (!metadata.IsEmpty && (metadata.Title != null || metadata.Artist != null || metadata.Album != null ||
        metadata.EncodedBy != null || metadata.CreationTime != null || metadata.CoverArt.Count != 0 ||
        metadata.TextEntries.Count != 0))
      throw new NotSupportedException("MGIF has no representation for general container metadata.");
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("MGIF writer already finished.");
    if (packet.StreamIndex == 1 && this._hasAudio) {
      if (this._audio.Count == 0 || !this._audio.Peek().Span.SequenceEqual(packet.Data.Span))
        throw new InvalidDataException("MGIF audio view does not match its frame block.");
      this._audio.Dequeue();
      return;
    }
    if (packet.StreamIndex != 0)
      throw new NotSupportedException($"MGIF cannot write stream {packet.StreamIndex}.");
    if (this._audio.Count != 0)
      throw new InvalidDataException("Missing MGIF audio packet before the next block.");
    // Validate every chunk before changing the output or the pending audio state.
    // In particular, a malformed chunk after a valid sound chunk must not
    // prevent the caller from retrying with a valid block.
    var audio = new List<ReadOnlyMemory<byte>>();
    foreach (var (type, chunk) in MgifContainer.Chunks(packet.Data)) {
      if (type != 4)
        continue;
      if (!this._hasAudio || chunk.Length % this._channels != 0)
        throw new InvalidDataException("MGIF block carries undeclared or non-channel-aligned audio.");
      audio.Add(chunk);
    }
    this._output.Write(packet.Data.Span);
    foreach (var chunk in audio)
      this._audio.Enqueue(chunk);
    ++this._blocks;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("MGIF writer already finished.");
    if (this._audio.Count != 0)
      throw new InvalidDataException("Missing MGIF audio packet.");
    this._finished = true;
    var result = this._output.ToArray();
    this._output.Dispose();
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(9), this._blocks);
    return result;
  }
}

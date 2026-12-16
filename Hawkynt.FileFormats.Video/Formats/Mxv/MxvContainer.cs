using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mxv;

/// <summary>Indexed legacy Caiman MXV, retaining coded pictures and PCM chunks without decoding.</summary>
[FormatMimeType("video/x-caiman-mxv")]
public sealed class MxvContainer : IVideoContainerReader<MxvContainer> {

  internal const int HeaderSize = 33;
  internal const int VideoRecordSize = 17;
  internal static ReadOnlySpan<byte> Signature => "Archivo MXV.\u001a"u8;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("MXV ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _videoCount;
  private readonly int _audioCount;
  private readonly int _dataStart;
  private readonly int _fps;
  private readonly int _audioSize;
  private readonly IReadOnlyList<MediaStreamInfo> _streams;

  private MxvContainer(ReadOnlyMemory<byte> data) {
    if (MatchesSignature(data.Span) != true)
      throw new NotSupportedException("Not a Caiman Archivo MXV file.");
    if (data.Length >= 17 && data.Span.Slice(13, 4).SequenceEqual("FHDR"u8))
      throw new NotSupportedException("Caiman MXV FHDR/VTBL/ATBL/AHDR/DATA (Vorbis variant) is not supported.");
    if (data.Length < HeaderSize)
      throw new InvalidDataException("Truncated legacy MXV header.");

    var header = data.Span;
    var videoCount = BinaryPrimitives.ReadUInt32LittleEndian(header[13..]);
    var audioCount = BinaryPrimitives.ReadUInt32LittleEndian(header[24..]);
    var tableEnd = HeaderSize + (long)videoCount * VideoRecordSize + (long)audioCount * 4;
    if (tableEnd > data.Length)
      throw new InvalidDataException("Truncated MXV offset tables.");
    if (videoCount == 0 && audioCount == 0)
      throw new InvalidDataException("MXV contains neither video nor audio.");

    this._data = data;
    this._dataStart = (int)tableEnd;
    this._videoCount = (int)videoCount;
    this._audioCount = (int)audioCount;
    this._fps = BinaryPrimitives.ReadUInt16LittleEndian(header[22..]);
    var streams = new List<MediaStreamInfo>(2);
    var privateHeader = data.Slice(13, 20);

    if (videoCount != 0) {
      var width = BinaryPrimitives.ReadUInt16LittleEndian(header[17..]);
      var height = BinaryPrimitives.ReadUInt16LittleEndian(header[19..]);
      var depth = header[21];
      if (width == 0 || height == 0 || this._fps == 0 || depth is < 8 or > 24)
        throw new InvalidDataException("Invalid legacy MXV video geometry or rate.");
      streams.Add(new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "yo-mxv",
        Width = width, Height = height, BitsPerPixel = depth,
        FrameRate = new(this._fps, 1), TimeBase = new(1, this._fps),
        DeclaredFrameCount = videoCount, ContainerPrivateData = privateHeader,
      });
    }

    if (audioCount != 0) {
      var sampleRate = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
      var depth = header[30];
      var channels = header[31];
      if (sampleRate == 0 || channels == 0)
        throw new InvalidDataException("Invalid legacy MXV PCM geometry.");
      if (depth is not (8 or 16))
        throw new NotSupportedException($"MXV PCM depth {depth} is not supported.");
      this._audioSize = sampleRate * channels * (depth / 8);
      streams.Add(new() {
        Index = streams.Count, Kind = MediaStreamKind.Audio,
        Codec = CodecTag.FromCharacters(depth == 8 ? "raw " : "sowt"),
        CodecId = depth == 8 ? "pcm_u8" : "pcm_s16le",
        SampleRate = sampleRate, Channels = channels, BitsPerSample = depth,
        TimeBase = new(1, 1), DeclaredFrameCount = audioCount,
        ContainerPrivateData = privateHeader,
      });
    }

    this._streams = streams.AsReadOnly();
  }

  public static string PrimaryExtension => ".mxv";
  public static string[] FileExtensions => [".mxv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.StartsWith(Signature) ? true : null;

  public static MxvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static MxvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static MxvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return new(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MxvContainer container) => container._streams;

  public static IEnumerable<CodedPacket> ReadPackets(MxvContainer container) {
    var video = 0;
    var audio = 0;
    while (video < container._videoCount || audio < container._audioCount)
      if (video < container._videoCount && (audio == container._audioCount || video <= (long)audio * container._fps))
        yield return container._VideoPacket(video++);
      else
        yield return container._AudioPacket(audio++);
  }

  public static IEnumerable<CodedPacket> ReadPackets(MxvContainer container, int streamIndex) {
    if ((uint)streamIndex >= (uint)container._streams.Count)
      yield break;
    if (container._streams[streamIndex].Kind == MediaStreamKind.Video)
      for (var i = 0; i < container._videoCount; ++i)
        yield return container._VideoPacket(i);
    else
      for (var i = 0; i < container._audioCount; ++i)
        yield return container._AudioPacket(i);
  }

  /// <summary>Reads one packet directly from the legacy offset table, without walking earlier payloads.</summary>
  /// <remarks>A returned non-keyframe may still require an earlier palette to decode.</remarks>
  public static CodedPacket ReadPacket(MxvContainer container, int streamIndex, int packetIndex) {
    ArgumentNullException.ThrowIfNull(container);
    ArgumentOutOfRangeException.ThrowIfNegative(streamIndex);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(streamIndex, container._streams.Count);
    var video = container._streams[streamIndex].Kind == MediaStreamKind.Video;
    ArgumentOutOfRangeException.ThrowIfNegative(packetIndex);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(packetIndex, video ? container._videoCount : container._audioCount);
    return video ? container._VideoPacket(packetIndex) : container._AudioPacket(packetIndex);
  }

  public static VideoMetadata Metadata(MxvContainer container) {
    var streams = new MediaStreamMetadata[container._streams.Count];
    for (var i = 0; i < streams.Length; ++i) {
      var stream = container._streams[i];
      streams[i] = new(stream.Index, stream.Kind, stream.Codec);
    }
    var videoDuration = container._videoCount == 0
      ? TimeSpan.Zero
      : new Rational(1, container._fps).Scale(container._videoCount);
    var audioDuration = TimeSpan.FromSeconds(container._audioCount);
    return new() {
      Streams = streams,
      Duration = videoDuration > audioDuration ? videoDuration : audioDuration,
    };
  }

  private CodedPacket _VideoPacket(int index) {
    var record = this._data.Slice(HeaderSize + index * VideoRecordSize, VideoRecordSize);
    var offset = BinaryPrimitives.ReadUInt32LittleEndian(record.Span);
    var size = BinaryPrimitives.ReadUInt32LittleEndian(record.Span[4..]);
    // The documented timestamp has no documented unit; use the nominal frame clock and
    // preserve the original value alongside flags and expanded length for remux.
    return new(0, this._Payload(offset, size), index, index, 1,
      IsKeyFrame: this._streams[0].BitsPerPixel == 16 ||
        (this._streams[0].BitsPerPixel == 8 && (record.Span[16] & 1) != 0),
      ContainerPrivateData: record[8..]);
  }

  private CodedPacket _AudioPacket(int index) {
    var at = HeaderSize + this._videoCount * VideoRecordSize + index * 4;
    var offset = BinaryPrimitives.ReadUInt32LittleEndian(this._data.Span[at..]);
    return new(this._videoCount == 0 ? 0 : 1, this._Payload(offset, (uint)this._audioSize),
      index, index, 1, IsKeyFrame: true);
  }

  private ReadOnlyMemory<byte> _Payload(uint offset, uint size) {
    if (offset < this._dataStart || (long)offset + size > this._data.Length)
      throw new InvalidDataException($"MXV payload at {offset} with length {size} lies outside the data area.");
    return this._data.Slice((int)offset, (int)size);
  }
}

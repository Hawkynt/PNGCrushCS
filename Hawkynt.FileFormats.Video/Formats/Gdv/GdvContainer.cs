using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Gdv;

/// <summary>Gremlin Digital Video's fixed-rate interleave of sound and coded pictures.</summary>
[FormatMimeType("video/x-gdv")]
public sealed class GdvContainer : IVideoContainerReader<GdvContainer> {

  internal const uint Magic = 0x29111994;
  internal const int HeaderSize = 24;
  internal const int PaletteSize = 768;
  internal static readonly CodecTag VideoCodec = new(Magic);
  internal static readonly CodecTag DpcmCodec = CodecTag.FromCharacters("GDPC");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _offset;
  private readonly int _fps;
  private readonly int _frames;
  private readonly int _samples;
  private readonly int _audioSize;
  private readonly int _soundFlags;
  private readonly int _sampleRate;
  private readonly int _width;
  private readonly int _height;
  private readonly int _depth;
  private readonly bool _hasVideo;
  private readonly ReadOnlyMemory<byte> _palette;

  private GdvContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    var span = data.Span;
    if (MatchesSignature(span) != true)
      throw new NotSupportedException("Not a Gremlin Digital Video file.");
    if (span.Length < HeaderSize)
      throw new InvalidDataException("Truncated GDV header.");
    this._frames = Read16(span, 6);
    this._fps = Read16(span, 8);
    if (this._fps == 0)
      throw new InvalidDataException("GDV frame rate is zero.");
    this._soundFlags = Read16(span, 10);
    this._sampleRate = Read16(span, 12);
    this._hasVideo = Read16(span, 16) != 0;
    var type = Read16(span, 14) & 7;
    this._depth = type switch { 1 => 8, 2 => 15, 3 => 16, 4 => 24, _ => 0 };
    this._width = Read16(span, 20);
    this._height = Read16(span, 22);
    if (this._hasVideo) {
      if (this._depth == 0)
        throw new NotSupportedException($"GDV image type {type} is not defined.");
      if (this._width == 0 || this._height == 0)
        (this._width, this._height) = _FixedSize(Read16(span, 4));
    }
    this._offset = HeaderSize + (this._hasVideo && (type & 1) != 0 ? PaletteSize : 0);
    if (data.Length < this._offset)
      throw new InvalidDataException("Truncated GDV initial palette.");
    this._palette = data.Slice(HeaderSize, this._offset - HeaderSize);
    if ((this._soundFlags & 1) != 0) {
      this._samples = this._sampleRate / this._fps;
      this._audioSize = this._samples * Channels(this._soundFlags) * (Bits(this._soundFlags) / 8) / (Packed(this._soundFlags) ? 2 : 1);
      if (this._samples == 0 || this._audioSize == 0)
        throw new InvalidDataException("GDV audio rate does not supply a complete sound block.");
    }
    if (!this._hasVideo && this._audioSize == 0)
      throw new InvalidDataException("GDV declares neither sound nor pictures.");
  }

  internal static int Read16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
  internal static int Channels(int flags) => 1 + ((flags >> 1) & 1);
  internal static int Bits(int flags) => (flags & 4) != 0 ? 16 : 8;
  internal static bool Packed(int flags) => (flags & 8) != 0;

  private static (int Width, int Height) _FixedSize(int id) => id switch {
    0 => (320, 200), 1 or 17 => (640, 200), 2 => (320, 167), 3 => (320, 180),
    4 => (320, 400), 5 => (320, 170), 6 => (160, 85), 7 => (160, 83),
    8 => (160, 90), 9 => (280, 128), 10 or 21 => (320, 240), 11 => (320, 201),
    16 => (640, 400), 18 => (640, 180), 19 => (640, 167), 20 => (640, 170),
    _ => throw new NotSupportedException($"Unknown GDV size ID {id}."),
  };

  public static string PrimaryExtension => ".gdv";
  public static string[] FileExtensions => [".gdv"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(header) == Magic;

  public static GdvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());
  public static GdvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }
  public static GdvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(GdvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var result = new List<MediaStreamInfo>(2);
    if (container._hasVideo)
      result.Add(new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "gdv",
        Width = container._width, Height = container._height, BitsPerPixel = container._depth,
        TimeBase = new(1, container._fps), FrameRate = new(container._fps, 1),
        DeclaredFrameCount = container._frames, CodecPrivateData = container._palette,
        ContainerPrivateData = container._data[..HeaderSize],
      });
    if (container._audioSize != 0)
      result.Add(new() {
        Index = result.Count, Kind = MediaStreamKind.Audio,
        Codec = Packed(container._soundFlags) ? DpcmCodec : new(1),
        CodecId = Packed(container._soundFlags) ? "gremlin_dpcm" : Bits(container._soundFlags) == 16 ? "pcm_s16le" : "pcm_u8",
        TimeBase = new(1, container._sampleRate), SampleRate = container._sampleRate,
        Channels = Channels(container._soundFlags), BitsPerSample = Bits(container._soundFlags),
        ContainerPrivateData = container._hasVideo ? default : container._data[..HeaderSize],
      });
    return result;
  }

  public static IEnumerable<CodedPacket> ReadPackets(GdvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = container._offset;
    long frame = 0;
    while (at < data.Length) {
      if (container._audioSize != 0) {
        if (data.Length - at < container._audioSize)
          throw new InvalidDataException("Truncated GDV audio block.");
        var sample = frame * container._samples;
        yield return new(container._hasVideo ? 1 : 0, data.Slice(at, container._audioSize), sample, sample, container._samples, !Packed(container._soundFlags));
        at += container._audioSize;
      }
      if (container._hasVideo) {
        if (data.Length - at < 8)
          throw new InvalidDataException("Truncated GDV frame header.");
        if (Read16(data.Span, at) != 0x1305)
          throw new InvalidDataException("Invalid GDV frame marker.");
        var length = 4 + Read16(data.Span, at + 2);
        if (data.Length - at - 4 < length)
          throw new InvalidDataException("Truncated GDV frame payload.");
        yield return new(0, data.Slice(at + 4, length), frame, frame, 1, frame == 0 || (data.Span[at + 4] & 0x40) != 0);
        at += 4 + length;
      }
      ++frame;
    }
  }

  public static VideoMetadata Metadata(GdvContainer container) {
    var streams = Streams(container);
    var declared = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      declared[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = declared };
  }
}

/// <summary>Packet-copy GDV writer; it does not encode compressed pictures or sound.</summary>
public sealed class GdvWriter : IVideoContainerWriter<GdvWriter> {
  private readonly MemoryStream _output = new();
  private readonly byte[] _header;
  private readonly bool _hasVideo;
  private readonly int _audioSize;
  private bool _expectAudio;
  private bool _finished;
  private int _frames;
  private int _largest;

  private GdvWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2)
      throw new NotSupportedException("GDV supports at most one video and one audio stream.");
    this._hasVideo = streams[0].Kind == MediaStreamKind.Video;
    var video = this._hasVideo ? streams[0] : null;
    var audio = streams.Count > (this._hasVideo ? 1 : 0) ? streams[^1] : null;
    if (streams[0].Index != 0 || (streams.Count == 2 && (!this._hasVideo || streams[1].Index != 1))
        || (video != null && video.Codec != GdvContainer.VideoCodec)
        || (audio != null && audio.Kind != MediaStreamKind.Audio))
      throw new NotSupportedException("GDV needs native GDV video and/or PCM or Gremlin DPCM audio.");
    var privateData = streams[0].ContainerPrivateData;
    if (privateData.Length != GdvContainer.HeaderSize || GdvContainer.MatchesSignature(privateData.Span) != true)
      throw new NotSupportedException("GDV packet copy requires the original 24-byte GDV header.");
    this._header = privateData.ToArray();
    var fps = GdvContainer.Read16(this._header, 8);
    var flags = GdvContainer.Read16(this._header, 10);
    if (fps == 0 || this._hasVideo != (GdvContainer.Read16(this._header, 16) != 0)
        || (audio != null) != ((flags & 1) != 0))
      throw new InvalidDataException("GDV stream list does not agree with the original header.");
    if (audio != null) {
      var rate = GdvContainer.Read16(this._header, 12);
      if (audio.SampleRate != rate || audio.Channels != GdvContainer.Channels(flags)
          || audio.BitsPerSample != GdvContainer.Bits(flags)
          || audio.Codec != (GdvContainer.Packed(flags) ? GdvContainer.DpcmCodec : new CodecTag(1)))
        throw new InvalidDataException("GDV audio geometry does not agree with the original header.");
      this._audioSize = rate / fps * audio.Channels * (audio.BitsPerSample / 8) / (GdvContainer.Packed(flags) ? 2 : 1);
      if (this._audioSize == 0)
        throw new InvalidDataException("GDV sound block is empty.");
    }
    this._expectAudio = audio != null;
    this._output.Write(this._header);
    if (video != null) {
      var paletteLength = (GdvContainer.Read16(this._header, 14) & 1) != 0 ? GdvContainer.PaletteSize : 0;
      if (video.CodecPrivateData.Length != paletteLength)
        throw new InvalidDataException("Incorrect GDV initial palette length.");
      this._output.Write(video.CodecPrivateData.Span);
    }
  }

  public static string PrimaryExtension => ".gdv";
  public static string[] FileExtensions => [".gdv"];
  public static GdvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("GDV writer is finished.");
    if (this._frames == ushort.MaxValue)
      throw new InvalidDataException("GDV frame count exceeds 16 bits.");
    if (this._expectAudio) {
      if (packet.StreamIndex != (this._hasVideo ? 1 : 0) || packet.Data.Length != this._audioSize)
        throw new InvalidDataException("GDV requires one correctly sized audio block before each picture.");
      this._output.Write(packet.Data.Span);
      if (this._hasVideo)
        this._expectAudio = false;
      else
        ++this._frames;
      return;
    }
    if (packet.StreamIndex != 0 || !this._hasVideo || packet.Data.Length is < 4 or > 65539)
      throw new InvalidDataException("Invalid GDV video packet.");
    var length = packet.Data.Length - 4;
    Span<byte> prefix = stackalloc byte[4];
    BinaryPrimitives.WriteUInt16LittleEndian(prefix, 0x1305);
    BinaryPrimitives.WriteUInt16LittleEndian(prefix[2..], (ushort)length);
    this._output.Write(prefix);
    this._output.Write(packet.Data.Span);
    this._largest = Math.Max(this._largest, length);
    ++this._frames;
    this._expectAudio = this._audioSize != 0;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("GDV writer is finished.");
    if (this._audioSize != 0 && !this._expectAudio)
      throw new InvalidDataException("GDV ends between its sound and picture.");
    this._finished = true;
    var bytes = this._output.ToArray();
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), (ushort)this._frames);
    if (this._hasVideo)
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(16), (ushort)Math.Max(this._largest, GdvContainer.Read16(this._header, 16)));
    return bytes;
  }
}

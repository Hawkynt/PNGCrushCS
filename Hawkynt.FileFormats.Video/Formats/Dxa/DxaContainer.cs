using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Dxa;

/// <summary>Feeble Files / ScummVM DXA video and optional embedded WAVE audio.</summary>
[FormatMimeType("video/x-dxa")]
public sealed class DxaContainer : IVideoContainerReader<DxaContainer> {

  internal static readonly CodecTag Codec = CodecTag.FromCharacters("DEXA");
  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _videoOffset;
  private readonly int _frameCount;
  private readonly MediaStreamInfo[] _streams;
  private readonly ReadOnlyMemory<byte> _audio;
  private readonly int _audioBlock;
  private readonly int _samplesPerBlock;

  private DxaContainer(ReadOnlyMemory<byte> data) {
    var header = data.Span;
    if (header.Length < 19 || !header[..4].SequenceEqual("DEXA"u8))
      throw new InvalidDataException("Invalid or truncated DXA header.");
    this._data = data;
    this._frameCount = BinaryPrimitives.ReadUInt16BigEndian(header[5..]);
    var width = BinaryPrimitives.ReadUInt16BigEndian(header[11..]);
    var height = BinaryPrimitives.ReadUInt16BigEndian(header[13..]);
    var flags = header[4];
    if ((flags & 0xC0) != 0) {
      if ((height & 1) != 0)
        throw new InvalidDataException("DXA scaled height must be even.");
      height >>= 1;
    }
    if (width == 0 || height == 0 || this._frameCount == 0)
      throw new InvalidDataException("DXA requires nonzero dimensions and frame count.");
    var interval = BinaryPrimitives.ReadInt32BigEndian(header[7..]);
    var timeBase = TimeBase(interval);
    var directVideo = header.Slice(15, 4).SequenceEqual("CMAP"u8) || header.Slice(15, 4).SequenceEqual("FRAM"u8);
    var privateData = new byte[directVideo ? 6 : 5];
    if (directVideo)
      privateData[5] = 1;
    privateData[0] = flags;
    header.Slice(7, 4).CopyTo(privateData.AsSpan(1));
    MediaStreamInfo video = new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = Codec,
      Width = width, Height = height, BitsPerPixel = 8,
      TimeBase = timeBase, FrameRate = new(timeBase.Denominator, timeBase.Numerator),
      DeclaredFrameCount = this._frameCount, ContainerPrivateData = privateData,
    };

    this._videoOffset = directVideo ? 15 : 19;
    if (directVideo || header.Slice(15, 4).SequenceEqual("NULL"u8)) {
      this._streams = [video];
      return;
    }
    if (!header.Slice(15, 4).SequenceEqual("WAVE"u8) || header.Length < 23)
      throw new InvalidDataException("DXA requires a NULL or WAVE sound marker.");
    var waveSize = BinaryPrimitives.ReadUInt32BigEndian(header[19..]);
    if (waveSize > data.Length - 23)
      throw new InvalidDataException("Truncated DXA WAVE section.");
    this._videoOffset = 23 + (int)waveSize;
    var wave = data.Slice(23, (int)waveSize);
    var (format, start, length) = DxaWave.Read(wave);
    this._audio = wave.Slice(start, length);
    this._audioBlock = BinaryPrimitives.ReadUInt16LittleEndian(format.Span[12..]);
    var tag = BinaryPrimitives.ReadUInt16LittleEndian(format.Span);
    var sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(format.Span[4..]);
    var channels = BinaryPrimitives.ReadUInt16LittleEndian(format.Span[2..]);
    if (this._audioBlock == 0 || sampleRate is 0 or > int.MaxValue || channels == 0)
      throw new InvalidDataException("Invalid DXA WAVE sample geometry.");
    this._samplesPerBlock = DxaWave.SamplesPerBlock(format.Span);
    byte[] envelope = [.. wave.Span[..start], .. wave.Span[(start + length)..]];
    this._streams = [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new(tag),
      SampleRate = (int)sampleRate, Channels = channels,
      BitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(format.Span[14..]),
      TimeBase = new(1, sampleRate), CodecPrivateData = format, ContainerPrivateData = envelope,
    }];
  }

  public static string PrimaryExtension => ".dxa";
  public static string[] FileExtensions => [".dxa"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 15 && header[..4].SequenceEqual("DEXA"u8)
      && BinaryPrimitives.ReadUInt16BigEndian(header[11..]) != 0
      && BinaryPrimitives.ReadUInt16BigEndian(header[13..]) != 0 ? true : null;

  public static DxaContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static DxaContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static DxaContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return new(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(DxaContainer container) => container._streams;

  public static VideoMetadata Metadata(DxaContainer container) => new() {
    Duration = container._streams[0].TimeBase.Scale(container._frameCount),
    Streams = container._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
  };

  public static IEnumerable<CodedPacket> ReadPackets(DxaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var at = container._videoOffset;
    var paired = !container._FitsLayout(false) && container._FitsLayout(true);
    var audioAt = 0;
    var audio = container._audio;
    var audioChunk = audio.IsEmpty ? 0L : ((audio.Length + (long)container._frameCount - 1) / container._frameCount
      + container._audioBlock - 1) / container._audioBlock * container._audioBlock;
    for (var frame = 0; frame < container._frameCount; ++frame) {
      if (audioAt < audio.Length) {
        var size = (int)Math.Min(audioChunk, audio.Length - audioAt);
        long? pts = container._samplesPerBlock == 0 ? null
          : (long)(audioAt / container._audioBlock) * container._samplesPerBlock;
        long? duration = container._samplesPerBlock == 0 ? null
          : (long)(size / container._audioBlock) * container._samplesPerBlock;
        yield return new(1, audio.Slice(audioAt, size), pts, pts, duration, true);
        audioAt += size;
      }
      var prefixLength = _PalettePlaceholder(container._data.Span[at..], paired);
      var sizeOfPacket = PacketLength(container._data.Span[(at + prefixLength)..], out var method, out var palette);
      yield return new(0, container._data.Slice(at + prefixLength, sizeOfPacket), frame, frame, 1,
        (method is 2 or 4 && (palette || frame == 0)) || (method == -1 && frame == 0),
        ContainerPrivateData: container._data.Slice(at, prefixLength));
      at += prefixLength + sizeOfPacket;
    }
    if (at != container._data.Length)
      throw new InvalidDataException("DXA contains bytes after its declared final frame.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(DxaContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  // The two wire grammars overlap at NULL + FRAM. A length-only preflight resolves
  // complete files without allocating packets or reading compressed pixels. On damage,
  // the lazy original-layout walk still reports the error after its complete prefix.
  private bool _FitsLayout(bool paired) {
    var at = this._videoOffset;
    try {
      for (var frame = 0; frame < this._frameCount; ++frame) {
        at += _PalettePlaceholder(this._data.Span[at..], paired);
        at += PacketLength(this._data.Span[at..], out _, out _);
      }
      return at == this._data.Length;
    } catch (InvalidDataException) {
      return false;
    }
  }

  private static int _PalettePlaceholder(ReadOnlySpan<byte> data, bool paired) {
    if (!paired)
      return 0;
    if (data.Length < 4)
      throw new InvalidDataException("Truncated DXA palette tag.");
    if (data[..4].SequenceEqual("NULL"u8))
      return 4;
    if (data[..4].SequenceEqual("CMAP"u8))
      return 0;
    throw new InvalidDataException("ScummVM frame has no palette tag.");
  }

  internal static Rational TimeBase(int interval) {
    long numerator = interval > 0 ? interval : interval < 0 && interval != int.MinValue ? -(long)interval : 1;
    long denominator = interval > 0 ? 1000 : interval < 0 && interval != int.MinValue ? 100000 : 10;
    var gcd = Hawkynt.FileFormats.Video.ContainerWriterTools.GreatestCommonDivisor(numerator, denominator);
    return new(numerator / gcd, denominator / gcd);
  }

  internal static int PacketLength(ReadOnlySpan<byte> data, out int method, out bool palette) {
    var at = 0;
    palette = false;
    while (data.Length - at >= 4 && data.Slice(at, 4).SequenceEqual("CMAP"u8)) {
      if (data.Length - at < 772)
        throw new InvalidDataException("Truncated DXA CMAP palette.");
      palette = true;
      at += 772;
    }
    if (data.Length - at < 4)
      throw new InvalidDataException("Truncated DXA frame tag.");
    if (data.Slice(at, 4).SequenceEqual("NULL"u8)) {
      method = -1;
      return at + 4;
    }
    if (!data.Slice(at, 4).SequenceEqual("FRAM"u8))
      throw new InvalidDataException("Unknown DXA frame tag.");
    if (data.Length - at < 9)
      throw new InvalidDataException("Truncated DXA FRAM header.");
    method = data[at + 4];
    var size = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 5)..]);
    if (size > 0xFFFFFF || size > data.Length - at - 9)
      throw new InvalidDataException("Invalid or truncated DXA FRAM payload.");
    return at + 9 + (int)size;
  }
}

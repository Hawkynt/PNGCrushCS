using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Cup;

/// <summary>Demultiplexes Humongous Entertainment CUP demo movies without decoding their playback commands.</summary>
[FormatMimeType("video/x-cup")]
public sealed class CupContainer : IVideoContainerReader<CupContainer> {

  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("CUP ");
  internal static readonly CodecTag BankCodec = CodecTag.FromCharacters("SFXB");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly ReadOnlyMemory<byte> _headers;
  private readonly ReadOnlyMemory<byte> _palette;
  private readonly ReadOnlyMemory<byte> _bank;
  private readonly int _period;
  private readonly int _width;
  private readonly int _height;
  private readonly int _start;
  private readonly long _end;

  private CupContainer(ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> headers, ReadOnlyMemory<byte> palette,
    ReadOnlyMemory<byte> bank, int period, int width, int height, int start, long end) {
    this._data = data;
    this._headers = headers;
    this._palette = palette;
    this._bank = bank;
    this._period = period;
    this._width = width;
    this._height = height;
    this._start = start;
    this._end = end;
  }

  public static string PrimaryExtension => ".cup";
  public static string[] FileExtensions => [".cup"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 22 && header[..4].SequenceEqual("BEAN"u8)
      && header.Slice(8, 4).SequenceEqual("HEAD"u8)
      && BinaryPrimitives.ReadUInt32BigEndian(header[12..]) == 14 ? true : null;

  public static CupContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static CupContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static CupContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CupContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "cup",
      Width = container._width, Height = container._height, BitsPerPixel = 8,
      TimeBase = new Rational(1, 1000), FrameRate = new Rational(1000, container._period),
      CodecPrivateData = container._palette, ContainerPrivateData = container._headers,
    };
    return container._bank.IsEmpty ? [video] : [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = BankCodec, CodecId = "SFXB",
    }];
  }

  public static VideoMetadata Metadata(CupContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._bank.IsEmpty
      ? new() { Streams = [new(0, MediaStreamKind.Video, VideoCodec)] }
      : new() { Streams = [new(0, MediaStreamKind.Video, VideoCodec), new(1, MediaStreamKind.Audio, BankCodec)] };
  }

  /// <summary>Enumerates native PCM sound effects in bank order, without executing playback commands.</summary>
  public static IEnumerable<CupSoundEffect> ReadSoundEffects(CupContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return CupSoundEffect.Read(container._bank);
  }

  /// <summary>Renders sound effects into mono signed PCM on the offline movie timeline.</summary>
  /// <remarks>Sound waits and game scripting are not modelled. This is separate from lossless packet copy.</remarks>
  public static IEnumerable<CupAudioBlock> RenderAudio(CupContainer container, int sampleRate = 11025) {
    ArgumentNullException.ThrowIfNull(container);
    return CupAudioRenderer.Render(container, sampleRate);
  }

  public static IEnumerable<CodedPacket> ReadPackets(CupContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    if (!container._bank.IsEmpty)
      yield return new(1, container._bank);

    foreach (var packet in _ReadVideoPackets(container))
      yield return packet;
  }

  private static IEnumerable<CodedPacket> _ReadVideoPackets(CupContainer container) {
    var at = container._start;
    long timestamp = 0;
    var period = container._period;
    while (at < container._end) {
      var end = _CompleteChunkEnd(container._data.Span, at, container._end);
      if (!container._data.Span.Slice(at, 4).SequenceEqual("BLOK"u8))
        throw new InvalidDataException("CUP DATA contains a non-BLOK record.");

      var payload = container._data.Slice(at + 8, end - at - 8);
      period = BlockPeriod(payload.Span, period);
      yield return new(0, payload, timestamp, timestamp, period);
      timestamp += period;
      at = end;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(CupContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return streamIndex switch {
      0 => _ReadVideoPackets(container),
      1 when !container._bank.IsEmpty => [new(1, container._bank)],
      _ => [],
    };
  }

  internal static int BlockPeriod(ReadOnlySpan<byte> block, int period) {
    var at = 0;
    while (at < block.Length) {
      var end = _CompleteChunkEnd(block, at, block.Length);
      var tag = block.Slice(at, 4);
      var length = end - at - 8;
      if (tag.SequenceEqual("RATE"u8)) {
        if (length != 2)
          throw new InvalidDataException("CUP RATE must contain a 16-bit period.");
        period = Math.Clamp((int)BinaryPrimitives.ReadInt16LittleEndian(block[(at + 8)..]), 1, 4000);
      } else if (tag.SequenceEqual("LZSS"u8))
        period = BlockPeriod(CupTriLz.Expand(block.Slice(at + 8, length)), period);
      else if (tag.SequenceEqual("RGBS"u8) && length != 768)
        throw new InvalidDataException("CUP RGBS must contain 256 RGB entries.");

      at = end;
    }
    return period;
  }

  private static CupContainer _Open(ReadOnlyMemory<byte> data) {
    var bytes = data.Span;
    if (MatchesSignature(bytes) != true)
      throw new InvalidDataException("CUP requires BEAN and a 14-byte HEAD chunk.");
    var end = _DeclaredChunkEnd(bytes, 0, uint.MaxValue);
    if (end < 22 || end < bytes.Length)
      throw new InvalidDataException("CUP BEAN length does not match the file.");

    var period = BinaryPrimitives.ReadUInt16LittleEndian(bytes[16..]);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(bytes[18..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(bytes[20..]);
    if (period == 0 || width == 0 || height == 0)
      throw new InvalidDataException("CUP HEAD contains zero geometry or frame period.");

    ReadOnlyMemory<byte> palette = default, bank = default;
    var at = 22;
    while (at < end) {
      var next = _DeclaredChunkEnd(bytes, at, end);
      var tag = bytes.Slice(at, 4);
      if (tag.SequenceEqual("DATA"u8)) {
        if (next != end)
          throw new InvalidDataException("CUP movie DATA must be the final BEAN child.");
        return new(data, data.Slice(8, at - 8), palette, bank, period, width, height, at + 8, next);
      }

      if (next > bytes.Length)
        throw new InvalidDataException("Truncated CUP header chunk.");
      var payload = data.Slice(at + 8, (int)next - at - 8);
      if (tag.SequenceEqual("RGBS"u8)) {
        if (payload.Length != 768)
          throw new InvalidDataException("CUP RGBS must contain 256 RGB entries.");
        palette = payload;
      } else if (tag.SequenceEqual("SFXB"u8)) {
        if (!bank.IsEmpty)
          throw new InvalidDataException("Multiple CUP SFXB banks are unsupported.");
        bank = data.Slice(at, (int)next - at);
      }

      at = (int)next;
    }
    throw new InvalidDataException("CUP has no movie DATA chunk.");
  }

  private static long _DeclaredChunkEnd(ReadOnlySpan<byte> data, int at, long parentEnd) {
    if (at < 0 || at > data.Length - 8 || at + 8L > parentEnd)
      throw new InvalidDataException("Truncated CUP chunk header.");
    var size = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 4)..]);
    var end = at + (long)size;
    if (size < 8 || end > parentEnd)
      throw new InvalidDataException("Invalid CUP chunk length.");
    return end;
  }

  private static int _CompleteChunkEnd(ReadOnlySpan<byte> data, int at, long parentEnd) {
    var end = _DeclaredChunkEnd(data, at, parentEnd);
    if (end > data.Length)
      throw new InvalidDataException("Truncated CUP chunk payload.");
    return (int)end;
  }
}

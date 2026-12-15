using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Hnm6;

/// <summary>Demultiplexes Cryo HNM6 normal and WARP pictures and their embedded audio.</summary>
/// <remarks>Only container framing is interpreted; compressed pictures and sound remain opaque.</remarks>
[FormatMimeType("video/x-hnm6")]
public sealed class Hnm6Container : IVideoContainerReader<Hnm6Container> {

  internal const int HeaderSize = 64;
  internal const int RiverworldHeaderSize = 128;
  internal const uint GroupSizeMask = 0x00FFFFFF;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _headerSize;
  private readonly bool _hasAudio;

  private Hnm6Container(ReadOnlyMemory<byte> data) {
    this._data = data;
    if (data.Length < HeaderSize || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Invalid or truncated HNM6 header.");
    if (BinaryPrimitives.ReadUInt16LittleEndian(data.Span[8..]) == 0
        || BinaryPrimitives.ReadUInt16LittleEndian(data.Span[10..]) == 0)
      throw new InvalidDataException("HNM6 declares an empty picture.");

    this._headerSize = IsRiverworld(data.Span) ? RiverworldHeaderSize : HeaderSize;
    if (data.Length < this._headerSize)
      throw new InvalidDataException("Truncated HNM6 Riverworld audio descriptor.");

    this._hasAudio = this._headerSize == RiverworldHeaderSize || this._FindAudio();
  }

  /// <summary>The canonical HNM6 extension.</summary>
  public static string PrimaryExtension => ".hnm";

  /// <summary>Extensions used for Cryo HNM6 movies.</summary>
  public static string[] FileExtensions => [".hnm", ".hns"];

  /// <summary>Only the exact HNM6 signature identifies this generation.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..4].SequenceEqual("HNM6"u8) ? true : null;

  internal static bool IsRiverworld(ReadOnlySpan<byte> data)
    => data.Length >= 108 && data[84..].StartsWith("HNMS 1.1 by SARRET Hubert"u8);

  internal static int NominalRate(ReadOnlySpan<byte> header)
    => BinaryPrimitives.ReadUInt16LittleEndian(header[24..]) is var rate && rate != 0 ? rate : 15;

  public static Hnm6Container FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static Hnm6Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static Hnm6Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Reports picture geometry and embedded audio, if present.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(Hnm6Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var header = container._data.Span;
    var rate = NominalRate(header);
    var timeBase = new Rational(1, rate);
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("hnm6"),
      CodecId = "hnm6",
      Width = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]),
      Height = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]),
      BitsPerPixel = header[7],
      DeclaredFrameCount = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]),
      FrameRate = new Rational(rate, 1),
      TimeBase = timeBase,
      ContainerPrivateData = container._data[..container._headerSize],
    };
    if (!container._hasAudio)
      return [video];

    var riverworld = container._headerSize == RiverworldHeaderSize;
    return [video, new() {
      Index = 1,
      Kind = MediaStreamKind.Audio,
      Codec = riverworld ? CodecTag.FromCharacters("SOUN") : CodecTag.FromCharacters("APC "),
      CodecId = riverworld ? "hnm6-soun" : "cryo-apc",
      SampleRate = riverworld ? _AudioField(header[64..]) : ((header[6] >> 4) & 6) * 11025,
      BitsPerSample = riverworld ? _AudioField(header[68..]) : 16,
      Channels = riverworld ? _AudioField(header[72..]) : (header[6] & 0x80) != 0 ? 2 : 1,
      TimeBase = timeBase,
    }];
  }

  private static int _AudioField(ReadOnlySpan<byte> data)
    => BinaryPrimitives.ReadUInt32LittleEndian(data) is var value && value <= int.MaxValue
      ? (int)value : throw new InvalidDataException("HNM6 audio descriptor value exceeds supported range.");

  private bool _FindAudio() {
    try {
      return this._Walk().Any(packet => packet.StreamIndex == 1);
    } catch (InvalidDataException) {
      // Preserve lazy failure semantics for the packet walk.
      return this._data.Span[6] != 0;
    } catch (NotSupportedException) {
      return this._data.Span[6] != 0;
    }
  }

  /// <summary>Walks frame groups in file order, retaining the member type and padding.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(Hnm6Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk();
  }

  public static IEnumerable<CodedPacket> ReadPackets(Hnm6Container container, int streamIndex)
    => ReadPackets(container).Where(packet => packet.StreamIndex == streamIndex);

  public static VideoMetadata Metadata(Hnm6Container container) {
    var streams = Streams(container);
    return new() {
      Duration = TimeSpan.FromSeconds((double)streams[0].DeclaredFrameCount!.Value / NominalRate(container._data.Span)),
      Streams = streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
    };
  }

  internal static bool IsVideo(string id) => id is "IX" or "IV" or "IW";

  internal static bool IsAudio(string id) => id is "AA" or "BB";

  private IEnumerable<CodedPacket> _Walk() {
    var data = this._data;
    var at = this._headerSize;
    long group = 0;
    while (at < data.Length) {
      if (data.Length - at < 4)
        throw new InvalidDataException("Truncated HNM6 frame group header.");
      var word = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[at..]);
      if (word == 0) {
        if (at + 4 != data.Length)
          throw new InvalidDataException("Unexpected bytes after the HNM6 end marker.");
        yield break;
      }

      var size = (int)(word & GroupSizeMask);
      if (size < 4 || size > data.Length - at)
        throw new InvalidDataException($"Invalid or truncated HNM6 frame group at {at}.");
      var end = at + size;
      var groupFlag = (byte)(word >> 24);
      at += 4;
      if (at == end)
        throw new NotSupportedException("Empty HNM6 frame groups cannot be represented as packets.");

      while (at < end) {
        if (end - at < 8)
          throw new InvalidDataException("Truncated HNM6 member header.");
        var memberSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[at..]);
        var padded = ((long)memberSize + 3) & ~3L;
        if (memberSize < 8 || padded > end - at)
          throw new InvalidDataException($"Invalid or truncated HNM6 member at {at}.");
        var id = Encoding.ASCII.GetString(data.Span.Slice(at + 4, 2));
        if (!IsVideo(id) && !IsAudio(id))
          throw new NotSupportedException($"Unsupported HNM6 member '{id}'.");
        if (this._headerSize == RiverworldHeaderSize && IsAudio(id))
          throw new NotSupportedException("Embedded APC members in Riverworld HNM6 are unsupported.");

        var payload = data.Slice(at + 8, (int)memberSize - 8);
        if (IsVideo(id) && payload.Length < 24)
          throw new InvalidDataException($"Truncated HNM6 {id} picture header.");
        var framing = new byte[5 + (int)(padded - memberSize)];
        data.Span.Slice(at + 4, 4).CopyTo(framing);
        framing[4] = groupFlag;
        data.Span.Slice(at + (int)memberSize, framing.Length - 5).CopyTo(framing.AsSpan(5));
        var key = id is "IX" or "IV" && BinaryPrimitives.ReadInt32LittleEndian(payload.Span) < 0;
        yield return new(IsVideo(id) ? 0 : 1, payload, group, group, IsVideo(id) ? 1 : null, key,
          ContainerPrivateData: framing);
        at += (int)padded;
      }

      if (this._headerSize == RiverworldHeaderSize) {
        if (data.Length - at < 8 || !data.Span[at..].StartsWith("SOUN"u8))
          throw new InvalidDataException("Missing or truncated HNM6 Riverworld SOUN header.");
        var soundSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(at + 4)..]);
        if (soundSize < 8 || soundSize > data.Length - at)
          throw new InvalidDataException("Invalid or truncated HNM6 Riverworld SOUN chunk.");
        var framing = new byte[] { (byte)'S', (byte)'O', (byte)'U', (byte)'N', groupFlag };
        yield return new(1, data.Slice(at + 8, (int)soundSize - 8), group, group,
          ContainerPrivateData: framing);
        at += (int)soundSize;
      }
      ++group;
    }
  }
}

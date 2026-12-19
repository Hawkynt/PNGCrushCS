using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Vgm;

/// <summary>Read-only VideoGram VGM1 and VGM2 (XVD) packet container.</summary>
/// <remarks>
/// Implements the published container framing, not the proprietary picture and sound codecs.
/// The VGM2 system streams, unknown flags and secondary video size are retained without
/// interpreting their undocumented semantics. See SPEC.md for the source and limitations.
/// </remarks>
[FormatMimeType("video/x-videogram")]
public sealed class VgmContainer : IVideoContainerReader<VgmContainer> {

  private readonly ReadOnlyMemory<byte> _data;
  private readonly bool _version2;
  private readonly int _packetOffset;
  private readonly MediaStreamInfo[] _streams;
  private readonly int[] _streamIndices;
  private readonly uint _duration;
  private readonly string? _comment;

  private VgmContainer(ReadOnlyMemory<byte> data, bool version2, int packetOffset, MediaStreamInfo[] streams, int[] streamIndices, uint duration, string? comment) {
    this._data = data;
    this._version2 = version2;
    this._packetOffset = packetOffset;
    this._streams = streams;
    this._streamIndices = streamIndices;
    this._duration = duration;
    this._comment = comment;
  }

  public static string PrimaryExtension => ".vgm";

  public static string[] FileExtensions => [".vgm", ".vg2", ".xvd"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length >= 4 && header[..4].SequenceEqual("VGM2"u8))
      return true;

    if (header.Length < 17 || !header.Slice(8, 4).SequenceEqual("head"u8))
      return null;

    // VGM1 has no leading magic. Check the header's minimum size, and the data marker
    // whenever the probe window contains it.
    var size = BinaryPrimitives.ReadUInt32BigEndian(header[12..]);
    if (header[16] == 0 || size < 1u + 14u * header[16] || size > int.MaxValue - 20)
      return null;

    return size + 20u > header.Length || header.Slice(16 + (int)size, 4).SequenceEqual("data"u8) ? true : null;
  }

  public static VgmContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static VgmContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static VgmContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(VgmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static VideoMetadata Metadata(VgmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = new MediaStreamMetadata[container._streams.Length];
    for (var i = 0; i < streams.Length; ++i) {
      var stream = container._streams[i];
      streams[i] = new(stream.Index, stream.Kind, stream.Codec, stream.Language, stream.Name);
    }

    return new() {
      Duration = TimeSpan.FromMilliseconds(container._duration),
      Streams = streams,
      TextEntries = container._comment is { } comment ? [new("Comment", comment)] : [],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(VgmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = container._packetOffset;
    while (at < data.Length) {
      var start = at;
      var id = _Take(data, ref at, 1).Span[0];
      var index = container._streamIndices[id];
      if (index < 0)
        throw new InvalidDataException($"VideoGram packet at {start} references undeclared stream {id}.");

      uint timestamp, payloadLength;
      if (container._version2) {
        var flags = _Take(data, ref at, 1).Span[0];
        var wideSize = (flags & 2) != 0;
        timestamp = _ReadVariable(data, ref at, (flags & 4) != 0);
        var totalSize = _ReadVariable(data, ref at, wideSize);
        if (container._streams[index].Kind == MediaStreamKind.Video)
          _ = _ReadVariable(data, ref at, wideSize);

        var headerLength = at - start;
        if (totalSize < headerLength)
          throw new InvalidDataException($"VGM2 packet at {start} declares a size smaller than its header.");

        payloadLength = totalSize - (uint)headerLength;
      } else {
        timestamp = _Read32(data, ref at, false);
        payloadLength = _Read32(data, ref at, false);
      }

      var privateData = data.Slice(start, at - start);
      var payload = _Take(data, ref at, payloadLength);
      // VGM2 flag bit 0 is the sync point the vendor splitter sets on the sample and enters into
      // its seek index; VGM1 has no flags and the Java player treats every frame alike.
      var key = container._version2 && (privateData.Span[1] & 1) != 0;
      yield return new(index, payload, PresentationTimestamp: timestamp, IsKeyFrame: key, ContainerPrivateData: privateData);
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(VgmContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  private static VgmContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < 16)
      throw new InvalidDataException("VideoGram file header is truncated.");

    var version2 = data.Span[..4].SequenceEqual("VGM2"u8);
    if (!version2 && !data.Span.Slice(8, 4).SequenceEqual("head"u8))
      throw new InvalidDataException("VideoGram VGM1 head or VGM2 signature is missing.");

    var at = version2 ? 4 : 0;
    var fileSize = _Read32(data, ref at, version2);
    var duration = _Read32(data, ref at, version2);
    if (fileSize != 0 && fileSize > data.Length)
      throw new InvalidDataException("VideoGram declared file size exceeds the available bytes.");

    var headerEnd = data.Length;
    if (!version2) {
      at += 4; // head
      var size = _Read32(data, ref at, false);
      if (size > data.Length - at)
        throw new InvalidDataException("VGM1 stream header extends beyond the file.");
      headerEnd = at + (int)size;
    }

    var header = data[..headerEnd];
    var count = _Take(header, ref at, 1).Span[0];
    if (count == 0)
      throw new InvalidDataException("VideoGram declares no streams.");

    string? comment = null;
    if (version2) {
      var commentLength = _Take(header, ref at, 1).Span[0];
      comment = Encoding.Latin1.GetString(_Take(header, ref at, commentLength).Span);
      _ = _Take(header, ref at, 1); // undocumented terminator
    }

    var streams = new MediaStreamInfo[count];
    var streamIndices = new int[256];
    Array.Fill(streamIndices, -1);
    for (var i = 0; i < count; ++i) {
      var start = at;
      byte id;
      uint codec;
      MediaStreamKind kind;
      byte type = 0;
      string? name = null;
      ReadOnlyMemory<byte> config;
      if (version2) {
        id = (byte)i;
        type = _Take(header, ref at, 1).Span[0];
        kind = type switch {
          1 => MediaStreamKind.Audio,
          2 => MediaStreamKind.Video,
          0 or 5 or 6 or 0xA5 or 0xE6 => MediaStreamKind.Data,
          _ => MediaStreamKind.Unknown,
        };
        codec = _Read32(header, ref at, true);
        var size = _Read32(header, ref at, true);
        config = _Take(header, ref at, size);
      } else {
        var nameLength = _Take(header, ref at, 1).Span[0];
        name = Encoding.Latin1.GetString(_Take(header, ref at, nameLength).Span);
        id = _Take(header, ref at, 1).Span[0];
        codec = _Read32(header, ref at, false);
        kind = codec switch {
          >= 3 and <= 9 or 0xAC3 => MediaStreamKind.Audio,
          0x010001 or 0x010002 or 0x010006 or 0x010007 or 0x010027 or 0x110027 or 0x210027 => MediaStreamKind.Video,
          _ => MediaStreamKind.Unknown,
        };
        _ = _Read32(header, ref at, false); // priority
        config = _Take(header, ref at, _Read32(header, ref at, false)); // size-prefixed stream header
      }

      if (streamIndices[id] >= 0)
        throw new InvalidDataException($"VideoGram declares stream ID {id} more than once.");

      streamIndices[id] = i;
      if (version2)
        name = _StreamTypeName(type);
      streams[i] = _Describe(i, kind, codec, name, config, header.Slice(start, at - start - config.Length), version2);
    }

    if (!version2) {
      if (at != headerEnd || !_Take(data, ref at, 4).Span.SequenceEqual("data"u8))
        throw new InvalidDataException("VGM1 stream header length or data marker is invalid.");
    }

    return new(data, version2, at, streams, streamIndices, duration, comment);
  }

  /// <summary>Names the VGM2 system stream types the vendor splitter (<c>VgmSplt.ax</c>) distinguishes.</summary>
  private static string? _StreamTypeName(byte type) => type switch {
    0 => "seek index",
    5 => "end marker",
    6 => "data",
    0xA5 => "ignored by the player",
    0xE6 => "access control",
    _ => null,
  };

  private static MediaStreamInfo _Describe(int index, MediaStreamKind kind, uint codec, string? name, ReadOnlyMemory<byte> config, ReadOnlyMemory<byte> privateData, bool version2) {
    var tag = codec switch {
      0x010001 => CodecTag.FromCharacters("VTLP"),
      0x010007 => CodecTag.FromCharacters("VGMV"),
      0xAC3 => new CodecTag(0x2000),
      _ => new CodecTag(codec),
    };
    var codecName = codec switch {
      4 => "TELP",
      3 or >= 5 and <= 9 => $"Muzip (0x{codec:X})",
      0xAC3 => "AC-3",
      0x010001 => "VT",
      0x010002 => "Domen",
      0x010006 => "V2K",
      0x010007 => "V2K-II",
      0x010027 => "XVD (0x010027)",
      0x110027 => "XVD 2.4",
      0x210027 => "XVD 2.5",
      _ => $"VideoGram codec 0x{codec:X8}",
    };

    var fields = config.Span;
    if (version2)
      fields = fields.Length >= 8 ? fields[8..] : [];

    var width = 0;
    var height = 0;
    var channels = 0;
    var sampleRate = 0;
    var frameRate = Rational.Unknown;
    if (kind == MediaStreamKind.Video && fields.Length >= 4) {
      width = BinaryPrimitives.ReadUInt16LittleEndian(fields);
      height = BinaryPrimitives.ReadUInt16LittleEndian(fields[2..]);
      if (fields.Length >= 24) {
        var extendedWidth = _PositiveInt(fields[8..]);
        var extendedHeight = _PositiveInt(fields[12..]);
        if (extendedWidth > 0 && extendedHeight > 0) {
          width = extendedWidth;
          height = extendedHeight;
        }

        var fps = BinaryPrimitives.ReadUInt32LittleEndian(fields[20..]);
        if (fps != 0)
          frameRate = new(fps, 1);
      }
    } else if (kind == MediaStreamKind.Audio && fields.Length >= 4) {
      channels = BinaryPrimitives.ReadUInt16LittleEndian(fields[2..]);
      if (fields.Length >= 8)
        sampleRate = _PositiveInt(fields[4..]);
    }

    return new() {
      Index = index,
      Kind = kind,
      Codec = tag,
      CodecId = codecName,
      Name = name,
      TimeBase = new(1, 1000),
      Width = width,
      Height = height,
      FrameRate = frameRate,
      Channels = channels,
      SampleRate = sampleRate,
      CodecPrivateData = config,
      ContainerPrivateData = privateData,
    };
  }

  private static int _PositiveInt(ReadOnlySpan<byte> bytes) {
    var value = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    if (value > int.MaxValue)
      throw new InvalidDataException("VideoGram stream geometry exceeds the supported integer range.");

    return (int)value;
  }

  private static uint _Read32(ReadOnlyMemory<byte> data, ref int at, bool littleEndian) {
    var bytes = _Take(data, ref at, 4).Span;
    return littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);
  }

  private static uint _ReadVariable(ReadOnlyMemory<byte> data, ref int at, bool wide)
    => wide ? _Read32(data, ref at, true) : BinaryPrimitives.ReadUInt16LittleEndian(_Take(data, ref at, 2).Span);

  private static ReadOnlyMemory<byte> _Take(ReadOnlyMemory<byte> data, ref int at, uint length) {
    if ((uint)at > (uint)data.Length || length > data.Length - at)
      throw new InvalidDataException($"VideoGram field at byte {at} extends beyond the available data.");

    var result = data.Slice(at, (int)length);
    at += (int)length;
    return result;
  }
}

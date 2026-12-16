using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Gng15;

/// <summary>The two documented GnG .15 image layouts.</summary>
public enum Gng15Mode {
  Indexed,
  Direct,
}

/// <summary>Size-prefixed opaque LZSS packets from Guts'n'Garters .15 images and animations.</summary>
[FormatMimeType("video/x-gng-15")]
public sealed class Gng15Container : IVideoContainerReader<Gng15Container> {
  private const int _PALETTE_SIZE = 512;
  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("GG15");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _packetStart;

  private Gng15Container(ReadOnlyMemory<byte> data, Gng15Mode mode) {
    this._data = data;
    this.Mode = mode;
    this._packetStart = mode switch {
      Gng15Mode.Indexed => _PALETTE_SIZE,
      Gng15Mode.Direct => 0,
      _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    if (data.Length <= this._packetStart)
      throw new InvalidDataException("GnG .15 has no frame data or its palette is truncated.");
  }

  /// <summary>The selected image layout; no native mode discriminator is documented.</summary>
  public Gng15Mode Mode { get; }

  public static string PrimaryExtension => ".15";
  public static string[] FileExtensions => [".15"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;

  public static Gng15Container FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static Gng15Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  /// <summary>Opens a known layout without requiring an intact final packet.</summary>
  public static Gng15Container FromBytes(byte[] data, Gng15Mode mode) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data, mode);
  }

  public static Gng15Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Gng15Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var indexed = container.Mode == Gng15Mode.Indexed;
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecId = "gg-15",
      Width = indexed ? 320 : 640,
      Height = indexed ? 240 : 480,
      BitsPerPixel = indexed ? 8 : 16,
      CodecPrivateData = indexed ? container._data[.._PALETTE_SIZE] : default,
    }];
  }

  public static VideoMetadata Metadata(Gng15Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _CODEC)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(Gng15Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = container._packetStart;
    while (at < data.Length) {
      if (!_TryReadPacket(data.Span, at, out var end))
        throw new InvalidDataException($"GnG .15 packet at byte {at} has an invalid or truncated compressed length.");

      yield return new(0, data.Slice(at + 4, end - at - 4));
      at = end;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(Gng15Container container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  private static Gng15Container _Open(ReadOnlyMemory<byte> data) {
    var direct = _Fits(data.Span, 0);
    var indexed = _Fits(data.Span, _PALETTE_SIZE);
    if (direct == indexed)
      throw new InvalidDataException(direct
        ? "GnG .15 fits both documented layouts; select the mode explicitly."
        : "GnG .15 has no complete documented packet layout.");

    return new(data, indexed ? Gng15Mode.Indexed : Gng15Mode.Direct);
  }

  private static bool _Fits(ReadOnlySpan<byte> data, int start) {
    if (start >= data.Length)
      return false;

    var at = start;
    while (at < data.Length) {
      if (!_TryReadPacket(data, at, out var end))
        return false;

      at = end;
    }

    return true;
  }

  private static bool _TryReadPacket(ReadOnlySpan<byte> data, int at, out int end) {
    end = at;
    if (data.Length - at < 4)
      return false;

    var size = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
    var payload = at + 4;
    if (size == 0 || size > (uint)(data.Length - payload))
      return false;

    end = payload + (int)size;
    return true;
  }
}

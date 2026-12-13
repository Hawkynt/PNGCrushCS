using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Nxv;

/// <summary>Adragon NXV watch video: 512-byte audio blocks with sequence-marked, length-delimited pictures.</summary>
/// <remarks>Wire layout from MultimediaWiki NXV; the original header and packet trailers remain accessible.
/// The obsolete playback format is read-only. Version 3.0.2 pictures are opaque.</remarks>
[FormatMimeType("video/x-nxv")]
public sealed class NxvContainer : IVideoContainerReader<NxvContainer> {

  private const int _BLOCK_SIZE = 512;
  private const int _AUDIO_SIZE = 500;
  private static readonly CodecTag _VIDEO_CODEC = CodecTag.FromCharacters("NXV ");
  private static readonly CodecTag _AUDIO_CODEC = CodecTag.FromCharacters(".mp3");
  private readonly MediaStreamInfo[] _streams;
  private readonly int _pictureSize;

  private NxvContainer(ReadOnlyMemory<byte> data, string version, int width, int height, int pictureSize) {
    this.Data = data;
    this.Version = version;
    this._pictureSize = pictureSize;
    var pointer = data.Span[23];
    var interval = pointer >= 24 ? data.Span[pointer] : 0;
    var (sampleRate, channels, byteRate) = _ReadWaveFormat(data.Span);
    var rate = byteRate > 0 && interval is 1 or 2 or 4
      ? new Rational(byteRate, _AUDIO_SIZE * interval)
      : Rational.Unknown;
    this._streams = [
      new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = _VIDEO_CODEC,
        CodecId = "NXV/" + version, Width = width, Height = height,
        BitsPerPixel = pictureSize != 0 ? 16 : 0,
        FrameRate = rate,
        TimeBase = rate.IsKnown ? new(rate.Denominator, rate.Numerator) : Rational.Unknown,
      },
      new() {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = _AUDIO_CODEC, CodecId = "A_MPEG/L3",
        SampleRate = sampleRate, Channels = channels,
        TimeBase = byteRate > 0 ? new(1, byteRate) : Rational.Unknown,
      },
    ];
  }

  /// <summary>The original file, including the undocumented header fields.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>The ASCII version from the file header.</summary>
  public string Version { get; }

  public static string PrimaryExtension => ".nxv";
  public static string[] FileExtensions => [".nxv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.StartsWith("NXV File\0"u8) ? true : null;

  public static NxvContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static NxvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < _BLOCK_SIZE)
      throw new InvalidDataException("NXV requires a complete 512-byte header.");
    if (MatchesSignature(data) != true)
      throw new NotSupportedException("The file does not have the NXV File signature.");

    var versionField = data.AsSpan(12, 8);
    var terminator = versionField.IndexOf((byte)0);
    if (terminator < 0)
      throw new InvalidDataException("NXV version is not NUL-terminated.");
    var version = Encoding.ASCII.GetString(versionField[..terminator]);
    int width = data[20], height = data[21];
    if (width == 0 || height == 0)
      throw new InvalidDataException("NXV picture geometry is zero.");
    var size = version switch {
      "1.0.0" => width * height * 2,
      "3.0.1" when width % 2 == 0 && height % 2 == 0 => width / 2 * (height / 2) * 2,
      "3.0.1" => throw new InvalidDataException("NXV 3.0.1 requires even display dimensions."),
      "3.0.2" => 0,
      _ => throw new NotSupportedException($"NXV version {version} is not documented."),
    };
    if (size > ushort.MaxValue)
      throw new InvalidDataException("NXV raster exceeds the 16-bit picture length field.");
    return new(data, version, width, height, size);
  }

  public static NxvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(NxvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  /// <summary>Walks audio blocks and pictures without copying their payloads.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(NxvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container.Data;
    var at = _BLOCK_SIZE;
    uint sequence = 0;
    long audioOffset = 0;
    var audioClock = container._streams[1].TimeBase.IsKnown;
    var videoClock = container._streams[0].TimeBase.IsKnown;
    while (at < data.Length) {
      if (data.Length - at < _BLOCK_SIZE)
        throw new InvalidDataException($"NXV audio block at {at} is truncated.");
      var trailer = data.Slice(at + _AUDIO_SIZE, _BLOCK_SIZE - _AUDIO_SIZE);
      var marker = BinaryPrimitives.ReadUInt32BigEndian(trailer.Span[4..]);
      var size = BinaryPrimitives.ReadUInt16LittleEndian(trailer.Span[8..]);
      yield return new(1, data.Slice(at, _AUDIO_SIZE),
        PresentationTimestamp: audioClock ? audioOffset : null,
        Duration: audioClock ? _AUDIO_SIZE : null, ContainerPrivateData: trailer);
      at += _BLOCK_SIZE;
      audioOffset += _AUDIO_SIZE;

      if (marker != sequence)
        continue;
      if (size == 0 || (container._pictureSize != 0 && size != container._pictureSize))
        throw new InvalidDataException($"NXV {container.Version} picture {sequence} has an invalid length of {size} bytes.");
      if (size > data.Length - at)
        throw new InvalidDataException($"NXV picture {sequence} at {at} is truncated.");
      yield return new(0, data.Slice(at, size),
        PresentationTimestamp: videoClock ? sequence : null,
        DecodeTimestamp: videoClock ? sequence : null,
        Duration: videoClock ? 1 : null, IsKeyFrame: container._pictureSize != 0);
      at += size;
      ++sequence;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(NxvContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  public static VideoMetadata Metadata(NxvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _VIDEO_CODEC), new(1, MediaStreamKind.Audio, _AUDIO_CODEC)] };
  }

  private static (int SampleRate, int Channels, long ByteRate) _ReadWaveFormat(ReadOnlySpan<byte> data) {
    if (data.Length < _BLOCK_SIZE * 2)
      return default;
    var audio = data.Slice(_BLOCK_SIZE, _AUDIO_SIZE);
    if (!audio.StartsWith("RIFF"u8) || !audio[8..].StartsWith("WAVE"u8))
      return default;
    for (var at = 12; at <= audio.Length - 8;) {
      var size = BinaryPrimitives.ReadUInt32LittleEndian(audio[(at + 4)..]);
      var start = at + 8;
      if (size > audio.Length - start)
        break;
      if (audio[at..].StartsWith("fmt "u8) && size >= 16) {
        var fmt = audio[start..];
        if (BinaryPrimitives.ReadUInt16LittleEndian(fmt) != 0x55)
          return default;
        var rate = BinaryPrimitives.ReadUInt32LittleEndian(fmt[4..]);
        if (rate > int.MaxValue)
          return default;
        return ((int)rate, BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..]),
          BinaryPrimitives.ReadUInt32LittleEndian(fmt[8..]));
      }
      at = start + (int)size + ((int)size & 1);
    }
    return default;
  }
}

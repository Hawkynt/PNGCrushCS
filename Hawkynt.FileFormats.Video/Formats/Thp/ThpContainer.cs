using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.Thp;

/// <summary>Nintendo THP films of GameCube and Wii, versions 1.0 and 1.1, and the little-endian ones of the Switch.</summary>
/// <remarks>
/// One video stream and, where the film has sound, one audio stream for each of its tracks. Converted from
/// FFmpeg <c>libavformat/thp.c</c> (LGPL-2.1-or-later), with the byte order and the audio blocks as
/// vgmstream (ISC) reads them; see <c>SPEC.md</c> and <c>THIRD-PARTY-NOTICE.Thp.txt</c>.
/// </remarks>
[FormatMimeType("video/x-thp")]
public sealed class ThpContainer : IVideoContainerReader<ThpContainer> {

  internal const int HeaderSize = 48, ComponentTableSize = 20;
  internal const uint Version10 = 0x00010000, Version11 = 0x00011000;
  internal const int PrivateSize = 13;
  private const int _MAXIMUM_TRACKS = 64;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly bool _littleEndian;
  private readonly uint _version, _frameCount, _firstFrameSize, _firstFrame, _videoType;
  private readonly Rational _rate;
  private readonly int _width, _height, _channels, _sampleRate, _tracks;

  private ThpContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    var span = data.Span;
    if (span.Length < HeaderSize || MatchesSignature(span) != true)
      throw new InvalidDataException("No THP header of version 1.0 or 1.1.");

    var little = this._littleEndian = span[4] == 0 && span[5] != 1;
    this._version = ThpBytes.Read32(span, 4, little);
    var rate = BitConverter.UInt32BitsToSingle(ThpBytes.Read32(span, 16, little));
    this._rate = ThpBytes.RateOf(rate);
    if (!this._rate.IsKnown)
      throw new InvalidDataException($"THP states {rate} pictures a second.");
    this._frameCount = ThpBytes.Read32(span, 20, little);
    this._firstFrameSize = ThpBytes.Read32(span, 24, little);
    this._firstFrame = ThpBytes.Read32(span, 40, little);

    var table = ThpBytes.Read32(span, 32, little);
    if (table < HeaderSize || table > span.Length - ComponentTableSize)
      throw new InvalidDataException("The THP component table lies outside the file.");
    var at = (int)table;
    var components = ThpBytes.Read32(span, at, little);
    var types = span.Slice(at + 4, 16);
    if (components is not (1 or 2) || types[0] != 0 || (components == 2 && types[1] != 1))
      throw new NotSupportedException("THP films hold pictures first and then, if at all, sound; this one names other components.");
    at += ComponentTableSize;

    var isNew = this._version == Version11;
    var need = (isNew ? 12 : 8) + (components == 1 ? 0 : isNew ? 16 : 12);
    if (need > span.Length - at)
      throw new InvalidDataException("Truncated THP component data.");
    var width = ThpBytes.Read32(span, at, little);
    var height = ThpBytes.Read32(span, at + 4, little);
    if (width is 0 or > ushort.MaxValue || height is 0 or > ushort.MaxValue)
      throw new InvalidDataException($"THP states pictures of {width}x{height}.");
    (this._width, this._height) = ((int)width, (int)height);
    this._videoType = isNew ? ThpBytes.Read32(span, at + 8, little) : 0;
    if (components == 1)
      return;

    at += isNew ? 12 : 8;
    var channels = ThpBytes.Read32(span, at, little);
    var frequency = ThpBytes.Read32(span, at + 4, little);
    var tracks = isNew ? ThpBytes.Read32(span, at + 12, little) : 1;
    if (channels is not (1 or 2) || frequency is 0 or > 384_000 || tracks is 0 or > _MAXIMUM_TRACKS)
      throw new InvalidDataException($"THP states {tracks} audio tracks of {channels} channels at {frequency} Hz.");
    (this._channels, this._sampleRate, this._tracks) = ((int)channels, (int)frequency, (int)tracks);
  }

  public static string PrimaryExtension => ".thp";
  public static string[] FileExtensions => [".thp"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && header.StartsWith("THP\0"u8)
       && (ThpBytes.Read32(header, 4, false) is Version10 or Version11 || ThpBytes.Read32(header, 4, true) is Version10 or Version11);

  public static ThpContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static ThpContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(ThpContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    // What no stream property states, for the writer: version, interlacing and byte order.
    var state = new byte[PrivateSize];
    "THP\0"u8.CopyTo(state);
    ThpBytes.Write32(state, 4, container._version, false);
    ThpBytes.Write32(state, 8, container._videoType, false);
    state[12] = container._littleEndian ? (byte)1 : (byte)0;

    var streams = new List<MediaStreamInfo> {
      new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = ThpVideoDecoder.Tag, CodecId = ThpVideoDecoder.CodecId,
        Width = container._width, Height = container._height, BitsPerPixel = 12,
        FrameRate = container._rate, TimeBase = new(container._rate.Denominator, container._rate.Numerator),
        DeclaredFrameCount = container._frameCount, ContainerPrivateData = state,
      },
    };
    for (var track = 1; track <= container._tracks; ++track)
      streams.Add(new() {
        Index = track, Kind = MediaStreamKind.Audio, Codec = ThpAdpcmDecoder.Tag,
        CodecId = container._littleEndian ? ThpAdpcmDecoder.LittleEndianCodecId : ThpAdpcmDecoder.CodecId,
        Channels = container._channels, SampleRate = container._sampleRate, TimeBase = new(1, container._sampleRate),
      });
    return streams;
  }

  /// <summary>Every frame's picture and then its audio blocks.</summary>
  /// <exception cref="InvalidDataException">The file ends before its last frame; the packets before that have been given.</exception>
  public static IEnumerable<CodedPacket> ReadPackets(ThpContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Packets();
  }

  private IEnumerable<CodedPacket> _Packets() {
    var samples = new long[this._tracks];
    var headerSize = this._tracks == 0 ? 12 : 16;
    long at = this._firstFrame, size = this._firstFrameSize;
    for (var frame = 0L; frame < this._frameCount; ++frame) {
      if (at + headerSize > this._data.Length)
        throw new InvalidDataException($"Truncated THP film: {frame} of {this._frameCount} frames.");
      var start = (int)at;
      var next = this._Read(start);
      var picture = this._Read(start + 8);
      var block = this._tracks == 0 ? 0 : this._Read(start + 12);
      if (headerSize + (long)picture + (long)block * this._tracks > size)
        throw new InvalidDataException($"THP frame {frame} holds more than its {size} bytes.");

      at += headerSize;
      yield return new(0, this._Slice(at, picture, frame), frame, frame, 1, true);
      at += picture;
      for (var track = 0; track < this._tracks && block > 0; ++track, at += block) {
        var data = this._Slice(at, block, frame);
        long? duration = block >= 8 ? ThpBytes.Read32(data.Span, 4, this._littleEndian) : null;
        yield return new(track + 1, data, samples[track], samples[track], duration, true);
        samples[track] += duration ?? 0;
      }

      at = start + size;
      size = next;
    }
  }

  private uint _Read(int at) => ThpBytes.Read32(this._data.Span, at, this._littleEndian);

  private ReadOnlyMemory<byte> _Slice(long at, uint size, long frame)
    => at + size <= this._data.Length ? this._data.Slice((int)at, (int)size)
      : throw new InvalidDataException($"Truncated THP film: frame {frame} of {this._frameCount} is cut.");
}

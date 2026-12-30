using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Eva;

/// <summary>Reads Tetsushi Yamamoto's EVA3, EVA4 and EVA5 palmtop animation files.</summary>
/// <remarks>
/// EVA3 has fixed-size raw pictures; EVA4 and EVA5 carry length-prefixed compressed pictures.
/// EVA5 can interleave fixed-size sound blocks. See eva-format.md for the documented wire layout
/// and the limitations of the available evidence. Writing is intentionally unsupported.
/// </remarks>
public sealed class EvaContainer : IVideoContainerReader<EvaContainer> {

  private const int _RAW_FRAME_LENGTH = 96 * 92 / 4;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _packetOffset;
  private readonly int _audioBits;
  private readonly int _sampleRate;
  private readonly int _audioBlockSize;

  /// <summary>The version stated by the signature (3, 4 or 5).</summary>
  public int Version { get; }
  /// <summary>The original comment bytes, excluding their DOS EOF terminator.</summary>
  public ReadOnlyMemory<byte> Comment { get; }
  /// <summary>The number of pictures declared in the file header.</summary>
  public int FrameCount { get; }
  /// <summary>Picture width in pixels.</summary>
  public int Width { get; }
  /// <summary>Picture height in pixels.</summary>
  public int Height { get; }
  /// <summary>Declared colour depth in bits per pixel.</summary>
  public int BitsPerPixel { get; }
  /// <summary>The aspect byte of EVA5 in sixteenths (0x18 is 1.5), or zero for EVA3 and EVA4, which have none.</summary>
  public int AspectParameter { get; }
  /// <summary>
  /// Pictures per second: declared by EVA3 and EVA4, and in EVA5 the rate at which its sound blocks play.
  /// Unknown where the file has neither.
  /// </summary>
  public Rational FrameRate { get; }

  private EvaContainer(ReadOnlyMemory<byte> data, int version, int commentLength, int packetOffset,
    int frameCount, int width, int height, int depth, int aspect, Rational rate, int audioBits, int sampleRate, int audioBlockSize) {
    this._data = data;
    this.Version = version;
    this.Comment = data.Slice(4, commentLength);
    this._packetOffset = packetOffset;
    this.FrameCount = frameCount;
    this.Width = width;
    this.Height = height;
    this.BitsPerPixel = depth;
    this.AspectParameter = aspect;
    this.FrameRate = rate;
    this._audioBits = audioBits;
    this._sampleRate = sampleRate;
    this._audioBlockSize = audioBlockSize;
  }

  public static string PrimaryExtension => ".eva";
  public static string[] FileExtensions => [".eva"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..3].SequenceEqual("EVA"u8) && header[3] is (byte)'3' or (byte)'4' or (byte)'5'
      ? true : null;

  public static EvaContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static EvaContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static EvaContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private static EvaContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (MatchesSignature(span) != true)
      throw new NotSupportedException("The file does not start with EVA3, EVA4 or EVA5.");
    var version = span[3] - '0';
    var commentLength = span[4..].IndexOf((byte)0x1A);
    if (commentLength < 0)
      throw new InvalidDataException("The EVA comment is missing its 0x1A terminator.");

    var at = 5 + commentLength;
    var headerLength = version == 5 ? 14 : 4;
    if (data.Length - at < headerLength)
      throw new InvalidDataException($"The EVA{version} header is truncated.");
    var header = span.Slice(at, headerLength);

    int frames = BinaryPrimitives.ReadUInt16LittleEndian(header);
    if (version != 5)
      return new(data, version, commentLength, at + headerLength, frames, 96, 92, 2, 0,
        header[2] == 0 ? Rational.Unknown : new(header[2], 1), 0, 0, 0);

    int width = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
    int height = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
    int depth = header[6], aspect = header[7], selector = header[8];
    int sampleRate = BinaryPrimitives.ReadUInt16LittleEndian(header[9..]);
    int audioSize = BinaryPrimitives.ReadUInt16LittleEndian(header[11..]);
    if (width == 0 || height == 0 || depth == 0)
      throw new InvalidDataException("EVA5 declares zero width, height or colour depth.");
    if (audioSize != 0 && selector > 1)
      throw new NotSupportedException($"EVA5 audio depth selector {selector} is not documented.");
    var samples = selector == 1 ? 2 * audioSize : audioSize;
    var divisor = (int)BigInteger.GreatestCommonDivisor(sampleRate, samples);
    var rate = sampleRate == 0 || samples == 0 ? Rational.Unknown : new Rational(sampleRate / divisor, samples / divisor);
    return new(data, version, commentLength, at + headerLength, frames, width, height, depth, aspect, rate,
      selector switch { 0 => 8, 1 => 4, _ => 0 }, sampleRate, audioSize);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(EvaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var rate = container.FrameRate;
    var timeBase = rate.IsKnown ? new Rational(rate.Denominator, rate.Numerator) : Rational.Unknown;
    var tag = CodecTag.FromCharacters($"EVA{container.Version}");
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = tag, Handler = tag,
      Width = container.Width, Height = container.Height, BitsPerPixel = container.BitsPerPixel,
      TimeBase = timeBase, FrameRate = rate,
      DeclaredFrameCount = container.FrameCount,
    };

    if (container._audioBlockSize == 0)
      return [video];

    return [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, CodecId = "EVA5 audio",
      TimeBase = timeBase, SampleRate = container._sampleRate, BitsPerSample = container._audioBits,
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(EvaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = container._packetOffset;
    for (var frame = 0; frame < container.FrameCount; ++frame) {
      var audioAt = at;
      var audioSize = container._audioBlockSize;
      if (audioSize > data.Length - at)
        throw new InvalidDataException($"EVA5 audio block {frame} is truncated.");
      at += audioSize;

      var size = _RAW_FRAME_LENGTH;
      if (container.Version != 3) {
        if (data.Length - at < 2)
          throw new InvalidDataException($"EVA{container.Version} picture {frame} is missing its length.");
        size = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[at..]);
        at += 2;
      }
      if (size > data.Length - at)
        throw new InvalidDataException($"EVA{container.Version} picture {frame} is truncated.");

      // Validate the entire record before exposing either of its packets.
      if (audioSize != 0)
        yield return new(1, data.Slice(audioAt, audioSize), frame, frame, 1, IsKeyFrame: true);
      yield return new(0, data.Slice(at, size), frame, frame, 1, IsKeyFrame: container.Version == 3 || frame == 0);
      at += size;
    }
    if (at != data.Length)
      throw new InvalidDataException($"EVA{container.Version} has bytes after its declared pictures.");
  }

  public static VideoMetadata Metadata(EvaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = Streams(container);
    var metadata = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      metadata[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec, Name: streams[i].CodecId);
    return new() {
      Streams = metadata,
      Duration = container.FrameRate.IsKnown ? streams[0].TimeBase.Scale(container.FrameCount) : null,
    };
  }
}

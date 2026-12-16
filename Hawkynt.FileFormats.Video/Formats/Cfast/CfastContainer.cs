using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Cfast;

/// <summary>Disney Animation Studio CFAST cel animation, with byte-exact coded frame packets.</summary>
public sealed class CfastContainer : IVideoContainerReader<CfastContainer> {

  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("GUCF");
  private readonly ReadOnlyMemory<byte> _data;
  private readonly MediaStreamInfo _stream;
  private readonly int _packetStart;

  private CfastContainer(ReadOnlyMemory<byte> data, MediaStreamInfo stream, int packetStart) {
    this._data = data;
    this._stream = stream;
    this._packetStart = packetStart;
  }

  /// <summary>The canonical filename extension.</summary>
  public static string PrimaryExtension => ".cft";

  /// <summary>The filename extensions claimed by this reader.</summary>
  public static string[] FileExtensions => [".cft"];

  /// <summary>Recognises the editable, studio-sample and locked CFAST signatures.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 4)
      return null;

    // A description can exceed the registry's bounded probe window, so the signature
    // identifies the format; complete structural validation belongs to _Open.
    return _HasSignature(header) ? true : null;
  }

  /// <summary>Opens a CFAST animation from a span, taking ownership of a copy.</summary>
  public static CfastContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  /// <summary>Opens a CFAST animation without copying the input buffer.</summary>
  public static CfastContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  /// <summary>Opens a CFAST animation file.</summary>
  public static CfastContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Returns the single video stream with its original codec and container configuration.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(CfastContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [container._stream];
  }

  /// <summary>Walks complete coded frames lazily. Truncated frames raise InvalidDataException.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(CfastContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = container._packetStart;
    for (long frame = 0; frame < container._stream.DeclaredFrameCount.GetValueOrDefault(); ++frame) {
      var start = at;
      for (var plane = 0; plane < container._stream.BitsPerPixel; ++plane) {
        var lengthAt = at;
        at = _Advance(data.Length, at, 4);
        var length = BinaryPrimitives.ReadUInt32BigEndian(data.Span.Slice(lengthAt, 4));
        at = _Advance(data.Length, at, length);
      }

      at = _SkipRecords(data, at, 3);
      at = _SkipRecords(data, at, 44);
      yield return new(0, data.Slice(start, at - start), frame, frame, 1, IsKeyFrame: true);
    }
  }

  /// <summary>Walks the selected stream; no other stream exists.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(CfastContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>Returns the duration declared by the header at the reference playback rate.</summary>
  public static VideoMetadata Metadata(CfastContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() {
      Duration = TimeSpan.FromSeconds(container._stream.DeclaredFrameCount.GetValueOrDefault() / 15.0),
      Streams = [new(0, MediaStreamKind.Video, _CODEC)],
    };
  }

  private static bool _HasSignature(ReadOnlySpan<byte> data)
    => data.Length >= 4 && (data[..4].SequenceEqual("GUCF"u8)
      || data[..4].SequenceEqual("STDY"u8) || data[..4].SequenceEqual("LOCK"u8));

  private static CfastContainer _Open(ReadOnlyMemory<byte> data) {
    var bytes = data.Span;
    if (!_HasSignature(bytes))
      throw new InvalidDataException("CFAST requires a GUCF, STDY or LOCK signature.");

    var at = 4;
    if (!bytes[..4].SequenceEqual("GUCF"u8)) {
      at = _Advance(bytes.Length, at, 2);
      at = _Advance(bytes.Length, at, BinaryPrimitives.ReadUInt16BigEndian(bytes[4..]));
    }

    var configAt = _Advance(bytes.Length, at, 16);
    var width = BinaryPrimitives.ReadUInt32BigEndian(bytes[at..]);
    var height = BinaryPrimitives.ReadUInt32BigEndian(bytes[(at + 4)..]);
    if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue)
      throw new InvalidDataException("CFAST raster dimensions must be positive Int32 values.");

    var extraAt = _Advance(bytes.Length, configAt, 8);
    var planes = bytes[configAt];
    if (planes is < 1 or > 5)
      throw new InvalidDataException($"CFAST bitplane count {planes} is outside 1–5.");

    var countAt = _Advance(bytes.Length, extraAt, bytes[configAt + 7]);
    var packetStart = _Advance(bytes.Length, countAt, 4);
    var frameCount = BinaryPrimitives.ReadUInt32BigEndian(bytes[countAt..]);
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      Handler = new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(bytes)),
      CodecId = "cfast",
      Width = (int)width,
      Height = (int)height,
      BitsPerPixel = planes,
      TimeBase = new Rational(1, 15),
      FrameRate = new Rational(15, 1),
      DeclaredFrameCount = frameCount,
      CodecPrivateData = data.Slice(configAt, countAt - configAt),
      ContainerPrivateData = data[..configAt],
    };

    return new(data, stream, packetStart);
  }

  private static int _SkipRecords(ReadOnlyMemory<byte> data, int at, int recordSize) {
    var payloadAt = _Advance(data.Length, at, 1);
    return _Advance(data.Length, payloadAt, (uint)(data.Span[at] * recordSize));
  }

  private static int _Advance(int end, int at, uint length) {
    if (length > (uint)(end - at))
      throw new InvalidDataException($"CFAST field at byte {at} requires {length} byte(s), but only {end - at} remain.");

    return at + (int)length;
  }
}

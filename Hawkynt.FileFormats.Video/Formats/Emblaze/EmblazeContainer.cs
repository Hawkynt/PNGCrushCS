using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Codecs.H263;
using FileFormat.H263Video;

namespace FileFormat.Emblaze;

/// <summary>Geo Interactive Emblaze EV2: length-prefixed H.263 video and optional GSM audio buffers.</summary>
/// <remarks>
/// Implements the documented layout at https://wiki.multimedia.cx/index.php/Emblaze.
/// The obsolete audio-only EA format and writing EV2 are not supported.
/// </remarks>
[FormatMimeType("video/x-emblaze")]
public sealed class EmblazeContainer : IVideoContainerReader<EmblazeContainer> {

  private const int _HEADER_SIZE = 44;
  private static ReadOnlySpan<byte> _Signature => "GEO INTERACTIVE MEDIA GROUP\u001a"u8;

  public required ReadOnlyMemory<byte> Data { get; init; }
  public required bool HasAudio { get; init; }
  public required int FramesPerHundredSeconds { get; init; }
  public required byte Reserved { get; init; }
  public required uint VideoBufferSize { get; init; }
  public required uint AudioBufferSize { get; init; }

  public static string PrimaryExtension => ".ev2";
  public static string[] FileExtensions => [".ev2"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 32 && header.StartsWith(_Signature)
       && BinaryPrimitives.ReadUInt32LittleEndian(header[28..]) == 2 ? true : null;

  public static EmblazeContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static EmblazeContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static EmblazeContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Emblaze EV2 file not found.", file.FullName);

    return _Open(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(EmblazeContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var rate = container.FramesPerHundredSeconds;
    var (width, height) = _Geometry(container.Data.Span);
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("H263"),
      CodecId = "H263",
      Width = width,
      Height = height,
      FrameRate = new(rate, 100),
      TimeBase = new(100, rate),
    };

    return container.HasAudio
      ? [video, new() {
        Index = 1,
        Kind = MediaStreamKind.Audio,
        Codec = CodecTag.FromCharacters("GSM "),
        CodecId = "GSM",
        SampleRate = 8000,
        Channels = 1,
      }]
      : [video];
  }

  public static IEnumerable<CodedPacket> ReadPackets(EmblazeContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container.Data;
    var at = _HEADER_SIZE;
    var stream = 0;
    long videoTick = 0;
    while (at < data.Length) {
      if (data.Length - at < 4)
        throw new InvalidDataException($"An Emblaze EV2 packet at byte {at} has a truncated length word.");

      var word = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[at..]);
      var size = (int)(word & 0x7FFFFFFFu);
      at += 4;
      if (size > data.Length - at)
        throw new InvalidDataException($"An Emblaze EV2 packet declares {size} bytes but only {data.Length - at} remain.");

      long? timestamp = stream == 0 ? videoTick++ : null;
      yield return new(stream, data.Slice(at, size),
        PresentationTimestamp: timestamp,
        DecodeTimestamp: timestamp,
        IsKeyFrame: (word & 0x80000000u) != 0);

      at += size;
      if (container.HasAudio)
        stream ^= 1;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(EmblazeContainer container, int streamIndex)
    => streamIndex == 0 || (streamIndex == 1 && container.HasAudio)
      ? ReadPackets(container).Where(p => p.StreamIndex == streamIndex)
      : [];

  public static VideoMetadata Metadata(EmblazeContainer container)
    => new() { Streams = Streams(container).Select(static s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray() };

  // Geometry is carried by H.263, not by EV2. Inspect just the first bounded
  // video buffer; unsupported or damaged codec headers must not prevent demux.
  private static (int Width, int Height) _Geometry(ReadOnlySpan<byte> data) {
    if (data.Length < _HEADER_SIZE + 4)
      return default;

    var size = (int)(BinaryPrimitives.ReadUInt32LittleEndian(data[_HEADER_SIZE..]) & 0x7FFFFFFFu);
    if (size > data.Length - _HEADER_SIZE - 4)
      return default;

    var picture = data.Slice(_HEADER_SIZE + 4, size);
    if (!H263VideoContainer.IsPictureStart(picture))
      return default;

    try {
      var reader = new H263BitReader(picture);
      reader.Skip(22);
      var header = H263PictureHeader.Parse(ref reader);
      return (header.Width, header.Height);
    } catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException) {
      return default;
    }
  }

  private static EmblazeContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException("An Emblaze EV2 file requires a 44-byte header.");

    var header = data.Span[.._HEADER_SIZE];
    if (!header.StartsWith(_Signature))
      throw new InvalidDataException("The file does not begin with the Geo Interactive signature.");

    var version = BinaryPrimitives.ReadUInt32LittleEndian(header[28..]);
    if (version != 2)
      throw new NotSupportedException($"Geo Interactive version {version} is not Emblaze EV2.");

    var rate = 100 * header[33] + header[34];
    if (header[34] >= 100 || rate == 0)
      throw new InvalidDataException("The Emblaze EV2 frame rate is invalid.");

    return new() {
      Data = data,
      HasAudio = header[32] != 0,
      FramesPerHundredSeconds = rate,
      Reserved = header[35],
      VideoBufferSize = BinaryPrimitives.ReadUInt32LittleEndian(header[36..]),
      AudioBufferSize = BinaryPrimitives.ReadUInt32LittleEndian(header[40..]),
    };
  }
}

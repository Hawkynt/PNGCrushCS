using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Lfd;

/// <summary>Reads the named resources of a LucasArts Landru film archive, without executing the film.</summary>
/// <remarks>
/// FILM contains instructions, not rendered pictures. Its dependent sprites, palettes and sounds
/// remain individually addressable resources. A FILM stream is the video stream: its first packet is
/// the script itself and every further tick of the declared duration is one small packet, so a
/// decoder that carries the whole archive as codec-private data can render one picture per tick. The
/// game states the tick rate outside the archive, in CUTSCENE.LST; the stream announces
/// <see cref="DefaultTicksPerSecond"/> instead, and <see cref="LfdSceneList"/> reads the real rate for
/// a caller that has the list.
/// </remarks>
[FormatMimeType("video/x-lfd")]
public sealed class LfdContainer : IVideoContainerReader<LfdContainer> {

  private const int _HEADER_SIZE = 16;

  /// <summary>The tick rate a FILM stream announces, because the archive itself states none.</summary>
  public const int DefaultTicksPerSecond = 10;

  /// <summary>The Dark Forces cutscene canvas a FILM stream announces.</summary>
  public const int CanvasWidth = 320, CanvasHeight = 200;
  private static readonly CodecTag _Film = CodecTag.FromCharacters("FILM");
  private static readonly CodecTag _Voice = CodecTag.FromCharacters("VOIC");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly Resource[] _resources;
  private readonly IReadOnlyList<MediaStreamInfo> _streams;

  private readonly record struct Resource(int Offset, int Length, int Ticks);

  private LfdContainer(ReadOnlyMemory<byte> data, Resource[] resources, MediaStreamInfo[] streams) {
    this._data = data;
    this._resources = resources;
    this._streams = Array.AsReadOnly(streams);
  }

  public static string PrimaryExtension => ".lfd";
  public static string[] FileExtensions => [".lfd"];

  /// <summary>Recognises a resource map containing a FILM directory entry in the probe prefix.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < _HEADER_SIZE || !header.StartsWith("RMAP"u8))
      return false;

    var size = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
    if (size == 0 || size % _HEADER_SIZE != 0 || size > int.MaxValue - _HEADER_SIZE)
      return false;

    var available = Math.Min((int)size, header.Length - _HEADER_SIZE);
    for (var at = 0; at <= available - _HEADER_SIZE; at += _HEADER_SIZE)
      if (header.Slice(_HEADER_SIZE + at, 4).SequenceEqual("FILM"u8))
        return true;

    return null;
  }

  public static LfdContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  /// <summary>Retains the caller's archive array without copying the resource payloads.</summary>
  public static LfdContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  /// <summary>Opens a resource-only companion archive, such as JEDISFX.LFD, without film probing.</summary>
  public static LfdContainer OpenCompanion(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data, requireFilm: false);
  }

  public static LfdContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>One named stream per resource in directory order, including unrecognised types.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(LfdContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  /// <summary>Returns resource payloads in storage order, each FILM followed by its tick packets.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(LfdContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    for (var i = 0; i < container._resources.Length; ++i)
      foreach (var packet in container._Packets(i))
        yield return packet;
  }

  /// <summary>Uses the validated resource directory to access a single resource directly.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(LfdContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return (uint)streamIndex < (uint)container._resources.Length ? container._Packets(streamIndex) : [];
  }

  /// <summary>Opens the archive a FILM stream carries as codec-private data, for its decoder.</summary>
  internal static LfdContainer FromResources(ReadOnlyMemory<byte> data) => _Open(data, requireFilm: false);

  public static VideoMetadata Metadata(LfdContainer container) {
    var streams = Streams(container);
    var metadata = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      metadata[i] = new(i, streams[i].Kind, streams[i].Codec, Name: streams[i].Name);

    return new() { Streams = metadata };
  }

  private IEnumerable<CodedPacket> _Packets(int index) {
    var resource = this._resources[index];
    var payload = this._data.Slice(resource.Offset, resource.Length);
    if (this._streams[index].Kind != MediaStreamKind.Video) {
      yield return new(index, payload);
      yield break;
    }

    // The script opens the film; each later tick only advances it, so its packet is the tick number.
    yield return new(index, payload, PresentationTimestamp: 0, IsKeyFrame: true);
    for (var tick = 1; tick < resource.Ticks; ++tick) {
      var data = new byte[2];
      BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)tick);
      yield return new(index, data, PresentationTimestamp: tick);
    }
  }

  /// <summary>The duration a version-four FILM prefix declares, or zero for any other payload.</summary>
  private static int _FilmTicks(ReadOnlySpan<byte> film)
    => film.Length >= 6 && BinaryPrimitives.ReadUInt16LittleEndian(film) == 4 ? BinaryPrimitives.ReadUInt16LittleEndian(film[2..]) : 0;

  private static LfdContainer _Open(ReadOnlyMemory<byte> data, bool requireFilm = true) {
    var bytes = data.Span;
    if (bytes.Length < _HEADER_SIZE || !bytes.StartsWith("RMAP"u8))
      throw new InvalidDataException("An LFD archive must start with an RMAP header.");

    var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]);
    if (size == 0 || size % _HEADER_SIZE != 0 || size > bytes.Length - _HEADER_SIZE)
      throw new InvalidDataException("The LFD RMAP directory has an invalid size.");

    var count = (int)size / _HEADER_SIZE;
    var at = _HEADER_SIZE + (int)size;
    // Every directory entry requires a second physical header, even for an empty resource.
    if (count > (bytes.Length - at) / _HEADER_SIZE)
      throw new InvalidDataException("The LFD resource headers cannot fit after RMAP.");

    var resources = new Resource[count];
    var streams = new MediaStreamInfo[count];
    var containsFilm = false;
    for (var i = 0; i < count; ++i) {
      var entry = bytes.Slice(_HEADER_SIZE + i * _HEADER_SIZE, _HEADER_SIZE);
      if (at > bytes.Length - _HEADER_SIZE || !bytes.Slice(at, _HEADER_SIZE).SequenceEqual(entry))
        throw new InvalidDataException($"LFD resource {i} does not match its RMAP header.");

      var length = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
      at += _HEADER_SIZE;
      if (length > bytes.Length - at)
        throw new InvalidDataException($"LFD resource {i} extends beyond the archive.");

      var type = new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(entry));
      var nameBytes = entry.Slice(4, 8);
      var terminator = nameBytes.IndexOf((byte)0);
      var name = Encoding.ASCII.GetString(terminator < 0 ? nameBytes : nameBytes[..terminator]);
      var isFilm = type == _Film;
      containsFilm |= isFilm;
      var ticks = isFilm ? _FilmTicks(bytes.Slice(at, (int)length)) : 0;
      resources[i] = new(at, (int)length, ticks);
      streams[i] = isFilm
        ? new() {
          Index = i,
          Kind = MediaStreamKind.Video,
          Codec = type,
          Name = name,
          Width = CanvasWidth,
          Height = CanvasHeight,
          BitsPerPixel = 8,
          TimeBase = new(1, DefaultTicksPerSecond),
          FrameRate = new(DefaultTicksPerSecond, 1),
          DeclaredFrameCount = ticks,
          CodecPrivateData = data,
        }
        : new() {
          Index = i,
          Kind = type == _Voice ? MediaStreamKind.Audio : MediaStreamKind.Data,
          Codec = type,
          Name = name,
        };

      at += (int)length;
    }

    if (at != bytes.Length)
      throw new InvalidDataException("The LFD archive has unlisted trailing bytes.");

    if (requireFilm && !containsFilm)
      throw new InvalidDataException("The LFD archive contains no FILM resource.");

    return new(data, resources, streams);
  }
}

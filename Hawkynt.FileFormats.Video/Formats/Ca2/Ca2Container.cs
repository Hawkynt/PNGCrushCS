using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Ca2;

/// <summary>Microcosm CA2 palette and opaque scalable-RLE video records.</summary>
/// <remarks>There is no magic signature. The size-field interpretation is provisional; see ca2-container-spec.md.</remarks>
[FormatMimeType("video/x-ca2")]
public sealed class Ca2Container : IVideoContainerReader<Ca2Container> {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("CA2 ");
  private const int _FRAME_HEADER_SIZE = 4;
  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _paletteLength;

  private Ca2Container(ReadOnlyMemory<byte> data, int paletteLength) {
    this._data = data;
    this._paletteLength = paletteLength;
  }

  /// <summary>The native file extension.</summary>
  public static string PrimaryExtension => ".ca2";
  /// <summary>Extensions understood by this reader.</summary>
  public static string[] FileExtensions => [".ca2"];

  /// <summary>CA2 has no signature; use an explicit format or file extension.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;

  /// <summary>Opens a copy of the input.</summary>
  public static Ca2Container FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  /// <summary>Opens the palette without copying the input or reading the frames.</summary>
  public static Ca2Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length == 0 || data[0] == 0 || data.Length < 1 + 3 * data[0])
      throw new InvalidDataException("CA2 has a missing or incomplete BRG palette.");
    return new(data, 1 + 3 * data[0]);
  }

  /// <summary>Opens a CA2 file.</summary>
  public static Ca2Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Describes the single paletted video stream and preserves its native palette.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(Ca2Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = Tag,
      CodecId = "ca2",
      Width = 320,
      Height = 200,
      BitsPerPixel = 8,
      CodecPrivateData = container._data[..container._paletteLength],
    }];
  }

  /// <summary>Returns complete, opaque frame payloads in storage order.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(Ca2Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = container._paletteLength;
    bool? bigEndian = null;
    while (true) {
      if (data.Length - at < _FRAME_HEADER_SIZE)
        throw new InvalidDataException($"CA2 frame header or terminator is incomplete at byte {at}.");

      var header = data.Span.Slice(at, _FRAME_HEADER_SIZE);
      if (header[0] != 0 || header[1] != 0)
        throw new InvalidDataException($"CA2 frame marker is not zero at byte {at}.");

      var little = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
      var big = BinaryPrimitives.ReadUInt16BigEndian(header[2..]);
      if (little == 0) {
        if (data.Length - at != _FRAME_HEADER_SIZE)
          throw new InvalidDataException("CA2 has trailing bytes after its terminator.");
        yield break;
      }

      if (bigEndian == null && little != big)
        bigEndian = _DetermineByteOrder(data.Span, at, little, big);

      var size = bigEndian == true ? big : little;
      var payloadAt = at + _FRAME_HEADER_SIZE;
      if (size > data.Length - payloadAt)
        throw new InvalidDataException($"CA2 frame payload is truncated at byte {at}.");

      yield return new(0, data.Slice(payloadAt, size), ContainerPrivateData: data.Slice(at, _FRAME_HEADER_SIZE));
      at = payloadAt + size;
    }
  }

  /// <summary>Only stream zero has packets.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(Ca2Container container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>Reports only the stream declaration; no other metadata is documented.</summary>
  public static VideoMetadata Metadata(Ca2Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, Tag)] };
  }

  // The text describes a size field but not its byte order. Only use an interpretation
  // with an observable next boundary; if both qualify, a complete record chain can
  // disambiguate them. Never choose between two plausible but incomplete chains.
  private static bool _DetermineByteOrder(ReadOnlySpan<byte> data, int at, int little, int big) {
    var payloadAt = at + _FRAME_HEADER_SIZE;
    var littleBoundary = _HasBoundary(data, payloadAt, little);
    var bigBoundary = _HasBoundary(data, payloadAt, big);
    if (littleBoundary != bigBoundary)
      return bigBoundary;

    if (littleBoundary) {
      var littleComplete = HasCompleteChain(data, at, false);
      var bigComplete = HasCompleteChain(data, at, true);
      if (littleComplete != bigComplete)
        return bigComplete;
    }

    throw new InvalidDataException($"CA2 frame size at byte {at} is ambiguous, invalid or truncated.");
  }

  private static bool _HasBoundary(ReadOnlySpan<byte> data, int payloadAt, int size) {
    if (size > data.Length - payloadAt)
      return false;
    var next = payloadAt + size;
    // A cut immediately after the payload or in the next marker is reported by the next walk step.
    return (data.Length - next) switch {
      0 => true,
      1 => data[next] == 0,
      _ => data[next] == 0 && data[next + 1] == 0,
    };
  }

  internal static bool HasCompleteChain(ReadOnlySpan<byte> data, int at, bool bigEndian) {
    while (data.Length - at >= _FRAME_HEADER_SIZE) {
      var header = data.Slice(at, _FRAME_HEADER_SIZE);
      if (header[0] != 0 || header[1] != 0)
        return false;
      var size = bigEndian
        ? BinaryPrimitives.ReadUInt16BigEndian(header[2..])
        : BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
      if (size == 0)
        return data.Length - at == _FRAME_HEADER_SIZE;
      at += _FRAME_HEADER_SIZE;
      if (size > data.Length - at)
        return false;
      at += size;
    }
    return false;
  }
}

/// <summary>Copies original CA2 frame records and palette without re-encoding their pixels.</summary>
/// <remarks>No external tool has yet validated output from this writer.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class Ca2Writer : IVideoContainerWriter<Ca2Writer> {

  private readonly MemoryStream _output = new();
  private readonly int _paletteLength;
  private bool _allowsLittleEndian = true;
  private bool _allowsBigEndian = true;
  private bool _finished;

  private Ca2Writer(ReadOnlySpan<byte> palette) {
    this._paletteLength = palette.Length;
    this._output.Write(palette);
  }

  /// <summary>The native file extension.</summary>
  public static string PrimaryExtension => ".ca2";
  /// <summary>Extensions understood by this writer.</summary>
  public static string[] FileExtensions => [".ca2"];

  /// <summary>Creates a packet-copy writer for one CA2 video stream.</summary>
  public static Ca2Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(Ca2Container.Tag))
      throw new NotSupportedException("CA2 carries only one scalable-RLE video stream; audio and other codecs are unsupported.");

    var stream = streams[0];
    if (stream.Width != 320 || stream.Height != 200 || stream.BitsPerPixel != 8)
      throw new NotSupportedException("CA2 requires a 320x200 paletted video stream.");
    if (stream.FrameRate.IsKnown || stream.TimeBase.IsKnown || stream.DeclaredFrameCount != null
        || stream.Language != null || stream.Name != null || !stream.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("CA2 cannot represent explicit stream timing, count or additional stream metadata.");

    var palette = stream.CodecPrivateData.Span;
    if (palette.IsEmpty || palette[0] == 0 || palette.Length != 1 + 3 * palette[0])
      throw new NotSupportedException("CA2 packet copying requires the original count and BRG palette.");

    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null
        || metadata.EncodedBy != null || metadata.CreationTime != null || metadata.Duration != null
        || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0
        || metadata.Streams.Count > 1
        || (metadata.Streams.Count == 1 && metadata.Streams[0] != new MediaStreamMetadata(0, MediaStreamKind.Video, Ca2Container.Tag)))
      throw new NotSupportedException("CA2 cannot represent additional container metadata.");

    return new(palette);
  }

  /// <summary>Copies one frame with its original four-byte record prefix.</summary>
  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The CA2 writer has already been finished.");
    if (packet.StreamIndex != 0 || packet.PresentationTimestamp != null || packet.DecodeTimestamp != null
        || packet.Duration != null || packet.IsKeyFrame || packet.FragmentOffsets != null)
      throw new InvalidDataException("CA2 requires opaque untimed packets from stream zero.");

    var size = packet.Data.Length;
    var header = packet.ContainerPrivateData.Span;
    if (header.Length != 4 || header[0] != 0 || header[1] != 0 || size is <= 0 or > ushort.MaxValue)
      throw new InvalidDataException("CA2 packet copying requires an original four-byte frame prefix and a nonempty payload.");

    var little = this._allowsLittleEndian && BinaryPrimitives.ReadUInt16LittleEndian(header[2..]) == size;
    var big = this._allowsBigEndian && BinaryPrimitives.ReadUInt16BigEndian(header[2..]) == size;
    if (!little && !big)
      throw new InvalidDataException("CA2 frame size does not match the payload or previous frame byte order.");

    this._allowsLittleEndian = little;
    this._allowsBigEndian = big;
    this._output.Write(header);
    this._output.Write(packet.Data.Span);
  }

  /// <summary>Appends the zero-size terminator and returns the complete file.</summary>
  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The CA2 writer has already been finished.");
    this._finished = true;
    this._output.Write(new byte[4]);
    // Consistent input prefixes can nevertheless serialize into two complete, distinct walks.
    // Neutral prefixes have identical lengths under both orders and need no such check.
    if (this._allowsLittleEndian != this._allowsBigEndian
        && Ca2Container.HasCompleteChain(this._output.GetBuffer().AsSpan(0, (int)this._output.Length),
          this._paletteLength, bigEndian: this._allowsLittleEndian))
      throw new InvalidDataException("CA2 output admits two distinct complete frame chains.");
    return this._output.ToArray();
  }
}

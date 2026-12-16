using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Vas;

/// <summary>A Lords of the Realm VAS animation, split into its indexed compressed frames.</summary>
[FormatMimeType("video/x-vas")]
public sealed class VasContainer : IVideoContainerReader<VasContainer> {

  private const int _HEADER_SIZE = 16;
  private const int _PALETTE_SIZE = 768;
  private const int _MIN_FRAME_SIZE = 4 * 8;
  private static readonly CodecTag _CODEC = CodecTag.FromCharacters("VAS ");

  private readonly uint[] _offsets;
  private readonly ReadOnlyMemory<byte> _data;
  private readonly MediaStreamInfo _stream;

  private VasContainer(ReadOnlyMemory<byte> data, uint[] offsets, MediaStreamInfo stream) {
    this._data = data;
    this._offsets = offsets;
    this._stream = stream;
  }

  public static string PrimaryExtension => ".vas";
  public static string[] FileExtensions => [".vas"];

  /// <summary>VAS has no magic bytes; select the reader by extension.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;

  public static VasContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static VasContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException("VAS fixed header is truncated.");

    var header = data.AsSpan();
    var mode = BinaryPrimitives.ReadUInt16LittleEndian(header);
    if (mode is not (0 or 1))
      throw new NotSupportedException($"VAS palette mode {mode} is not documented.");

    var count = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
    if (width == 0 || height == 0)
      throw new InvalidDataException("VAS picture dimensions must be positive.");

    var paletteAt = _HEADER_SIZE + count * sizeof(uint);
    var paletteLength = mode == 1 ? _PALETTE_SIZE : 0;
    var minimumOffset = paletteAt + paletteLength;
    if (data.Length < minimumOffset)
      throw new InvalidDataException("VAS frame offset table or embedded palette is truncated.");

    var offsets = new uint[count];
    for (var i = 0; i < count; ++i) {
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(header[(_HEADER_SIZE + i * sizeof(uint))..]);
      if (offset < minimumOffset || (i > 0 && (long)offset - offsets[i - 1] < _MIN_FRAME_SIZE))
        throw new InvalidDataException($"VAS frame {i} has a backwards or overlapping offset.");

      // File-length validation belongs to the lazy walk so earlier complete packets survive truncation.
      offsets[i] = offset;
    }

    return new(data, offsets, new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _CODEC,
      CodecId = "vas",
      Width = width,
      Height = height,
      BitsPerPixel = 8,
      DeclaredFrameCount = count,
      CodecPrivateData = data.AsMemory(paletteAt, paletteLength),
      ContainerPrivateData = data.AsMemory(0, _HEADER_SIZE),
    });
  }

  public static VasContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(ReadSelfContained(file));
  }

  /// <summary>Resolves an exact same-stem .256 companion, if present, for mode-zero files.</summary>
  public static byte[] ReadSelfContained(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    var data = File.ReadAllBytes(file.FullName);
    if (data.Length < _HEADER_SIZE || BinaryPrimitives.ReadUInt16LittleEndian(data) != 0)
      return data;

    var sidecar = Path.ChangeExtension(file.FullName, ".256");
    return File.Exists(sidecar) ? WithExternalPalette(data, File.ReadAllBytes(sidecar)) : data;
  }

  /// <summary>Creates a self-contained representation of a mode-zero file with a caller-selected palette.</summary>
  public static byte[] WithExternalPalette(byte[] data, ReadOnlySpan<byte> palette) {
    ArgumentNullException.ThrowIfNull(data);
    var container = FromBytes(data);
    if (BinaryPrimitives.ReadUInt16LittleEndian(data) != 0)
      throw new InvalidDataException("VAS already has an embedded palette.");
    if (palette.Length != _PALETTE_SIZE)
      throw new InvalidDataException("VAS external .256 palette must contain exactly 768 bytes.");
    if (data.Length > int.MaxValue - _PALETTE_SIZE)
      throw new InvalidDataException("VAS with its palette exceeds the supported file size.");

    var at = _HEADER_SIZE + container._offsets.Length * sizeof(uint);
    var result = new byte[data.Length + _PALETTE_SIZE];
    data.AsSpan(0, at).CopyTo(result);
    palette.CopyTo(result.AsSpan(at));
    data.AsSpan(at).CopyTo(result.AsSpan(at + _PALETTE_SIZE));
    BinaryPrimitives.WriteUInt16LittleEndian(result, 1);
    for (var i = 0; i < container._offsets.Length; ++i) {
      var offset = container._offsets[i];
      if (offset > uint.MaxValue - _PALETTE_SIZE)
        throw new InvalidDataException("VAS frame offset overflows after inserting the palette.");
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(_HEADER_SIZE + i * sizeof(uint)), offset + _PALETTE_SIZE);
    }
    return result;
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(VasContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [container._stream];
  }

  public static IEnumerable<CodedPacket> ReadPackets(VasContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var offsets = container._offsets;
    for (var i = 0; i < offsets.Length; ++i) {
      var start = (long)offsets[i];
      var end = i + 1 < offsets.Length ? (long)offsets[i + 1] : data.Length;
      if (end > data.Length || end - start < _MIN_FRAME_SIZE)
        throw new InvalidDataException($"VAS frame {i} has a truncated or out-of-range packet window.");

      var packet = data.Slice((int)start, (int)(end - start));
      yield return new(StreamIndex: 0, Data: packet, IsKeyFrame: VasFrameLayout.IsIntra(packet.Span));
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(VasContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(VasContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _CODEC)] };
  }
}

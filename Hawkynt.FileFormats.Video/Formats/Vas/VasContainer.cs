using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Vas;

/// <summary>A Lords of the Realm VAS animation, split into its indexed frames.</summary>
/// <remarks>
/// Mode 1 files embed their palette and store every frame as four raw VGA byte planes; mode 0 files
/// store run-length/XOR-delta plane records and take their palette from a same-stem .256 file. The
/// original mode-0 movies leave width and height zero for the full 320x200 screen.
/// </remarks>
[FormatMimeType("video/x-vas")]
public sealed class VasContainer : IVideoContainerReader<VasContainer> {

  internal const int HeaderSize = 16;
  internal const int PaletteSize = 768;
  internal const int ScreenWidth = 320;
  internal const int ScreenHeight = 200;
  private const int _MIN_PLANE_FRAME = 4 * 8;
  internal static readonly CodecTag Codec = CodecTag.FromCharacters("VAS ");

  // A transport for a mode-0 file and its .256 companion, so both survive as one byte array.
  private static ReadOnlySpan<byte> _EnvelopeMagic => "VAS+.256"u8;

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
    ReadOnlyMemory<byte> file = data;
    ReadOnlyMemory<byte> palette = ReadOnlyMemory<byte>.Empty;
    if (data.AsSpan().StartsWith(_EnvelopeMagic)) {
      if (data.Length < _EnvelopeMagic.Length + PaletteSize)
        throw new InvalidDataException("VAS palette transport is truncated.");
      palette = data.AsMemory(_EnvelopeMagic.Length, PaletteSize);
      file = data.AsMemory(_EnvelopeMagic.Length + PaletteSize);
    }

    var header = file.Span;
    if (header.Length < HeaderSize)
      throw new InvalidDataException("VAS fixed header is truncated.");

    var mode = BinaryPrimitives.ReadUInt16LittleEndian(header);
    if (mode is not (0 or 1))
      throw new NotSupportedException($"VAS mode {mode} is not documented.");
    if (mode == 1 && !palette.IsEmpty)
      throw new InvalidDataException("A VAS with an embedded palette takes no companion palette.");

    var count = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
    var (width, height) = Geometry(header);
    if (width == 0 || height == 0)
      throw new InvalidDataException("VAS picture dimensions must be positive.");

    var paletteAt = HeaderSize + count * sizeof(uint);
    var minimumOffset = paletteAt + (mode == 1 ? PaletteSize : 0);
    if (header.Length < minimumOffset)
      throw new InvalidDataException("VAS frame offset table or embedded palette is truncated.");
    if (mode == 1)
      palette = file.Slice(paletteAt, PaletteSize);

    var minimumFrame = mode == 1 ? (long)width * height : _MIN_PLANE_FRAME;
    var offsets = new uint[count];
    for (var i = 0; i < count; ++i) {
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(header[(HeaderSize + i * sizeof(uint))..]);
      if (offset < minimumOffset || (i > 0 && (long)offset - offsets[i - 1] < minimumFrame))
        throw new InvalidDataException($"VAS frame {i} has a backwards or overlapping offset.");

      // File-length validation belongs to the lazy walk so earlier complete packets survive truncation.
      offsets[i] = offset;
    }

    return new(file, offsets, new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = Codec,
      CodecId = "vas",
      Width = width,
      Height = height,
      BitsPerPixel = 8,
      DeclaredFrameCount = count,
      CodecPrivateData = palette,
      ContainerPrivateData = file[..HeaderSize],
    });
  }

  /// <summary>The picture size a header declares; zero for both means the 320x200 screen.</summary>
  internal static (int Width, int Height) Geometry(ReadOnlySpan<byte> header) {
    var width = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
    return width == 0 && height == 0 ? (ScreenWidth, ScreenHeight) : (width, height);
  }

  public static VasContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(ReadSelfContained(file));
  }

  /// <summary>Packs a mode-zero file with its exact same-stem .256 companion, if present.</summary>
  public static byte[] ReadSelfContained(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    var data = File.ReadAllBytes(file.FullName);
    if (data.Length < HeaderSize || BinaryPrimitives.ReadUInt16LittleEndian(data) != 0)
      return data;

    var sidecar = Path.ChangeExtension(file.FullName, ".256");
    return File.Exists(sidecar) ? WithExternalPalette(data, File.ReadAllBytes(sidecar)) : data;
  }

  /// <summary>Joins a mode-zero file and a caller-selected palette into one transport array.</summary>
  /// <remarks>The file itself is not changed: mode 1 would mean raw frames, not a palette alone.</remarks>
  public static byte[] WithExternalPalette(byte[] data, ReadOnlySpan<byte> palette) {
    ArgumentNullException.ThrowIfNull(data);
    FromBytes(data);
    if (BinaryPrimitives.ReadUInt16LittleEndian(data) != 0)
      throw new InvalidDataException("VAS already has an embedded palette.");
    if (palette.Length != PaletteSize)
      throw new InvalidDataException("VAS external .256 palette must contain exactly 768 bytes.");

    var result = new byte[checked(_EnvelopeMagic.Length + PaletteSize + data.Length)];
    _EnvelopeMagic.CopyTo(result);
    palette.CopyTo(result.AsSpan(_EnvelopeMagic.Length));
    data.CopyTo(result, _EnvelopeMagic.Length + PaletteSize);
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
    var raw = BinaryPrimitives.ReadUInt16LittleEndian(data.Span) == 1;
    var frameSize = (long)container._stream.Width * container._stream.Height;
    for (var i = 0; i < offsets.Length; ++i) {
      var start = (long)offsets[i];
      var end = i + 1 < offsets.Length ? (long)offsets[i + 1] : data.Length;
      if (end > data.Length || end - start < (raw ? frameSize : _MIN_PLANE_FRAME))
        throw new InvalidDataException($"VAS frame {i} has a truncated or out-of-range packet window.");

      var packet = data.Slice((int)start, (int)(end - start));
      yield return new(StreamIndex: 0, Data: packet, IsKeyFrame: raw || VasFrameLayout.IsIntra(packet.Span));
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(VasContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(VasContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, Codec)] };
  }
}

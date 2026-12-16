using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CelestialDxv;

/// <summary>Reads the size-prefixed opaque frame records of the Celestial Impact intro.</summary>
public sealed class CelestialDxvContainer : IVideoContainerReader<CelestialDxvContainer> {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("DXV ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly bool _bigEndian;
  private readonly uint _count;

  private CelestialDxvContainer(ReadOnlyMemory<byte> data, bool bigEndian) {
    this._data = data;
    this._bigEndian = bigEndian;
    this._count = ReadSize(data.Span, bigEndian);
  }

  public static string PrimaryExtension => ".dxv";
  public static string[] FileExtensions => [".dxv"];

  // Neither the frame count nor the first size is a magic signature.
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;

  public static CelestialDxvContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static CelestialDxvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static CelestialDxvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CelestialDxvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = Tag,
      CodecId = "dxv",
      Width = 400,
      Height = 300,
      BitsPerPixel = 8,
      DeclaredFrameCount = container._count,
      ContainerPrivateData = new byte[] { container._bigEndian ? (byte)1 : (byte)0 },
    }];
  }

  public static VideoMetadata Metadata(CelestialDxvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, Tag)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(CelestialDxvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var at = 4;
    for (uint frame = 0; frame < container._count; ++frame) {
      if (!_TryFrame(container._data.Span, at, container._bigEndian, out var length))
        throw new InvalidDataException($"DXV frame {frame} has an invalid or truncated size/payload at byte {at}.");

      at += 4;
      yield return new(0, container._data.Slice(at, length), IsKeyFrame: true);
      at += length;
    }

    if (at != container._data.Length)
      throw new InvalidDataException("DXV has trailing bytes after the declared frame count.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(CelestialDxvContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  internal static uint ReadSize(ReadOnlySpan<byte> bytes, bool bigEndian)
    => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);

  private static bool _TryFrame(ReadOnlySpan<byte> data, int at, bool bigEndian, out int length) {
    length = 0;
    if (at > data.Length - 4)
      return false;
    var size = ReadSize(data[at..], bigEndian);
    if (size == 0 || size > (uint)(data.Length - at - 4))
      return false;
    length = (int)size;
    return true;
  }

  private static bool _Fits(ReadOnlySpan<byte> data, bool bigEndian) {
    var count = ReadSize(data, bigEndian);
    if (count == 0 || count > (uint)((data.Length - 4) / 5))
      return false;

    var at = 4;
    for (uint frame = 0; frame < count; ++frame) {
      if (!_TryFrame(data, at, bigEndian, out var size))
        return false;
      at += 4 + size;
    }
    return at == data.Length;
  }

  private static CelestialDxvContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < 9 || ReadSize(span, false) == 0)
      throw new InvalidDataException("DXV requires a nonzero frame count and at least one complete frame.");

    var little = _TryFrame(span, 4, false, out _);
    var big = _TryFrame(span, 4, true, out _);
    if (little != big)
      return new(data, big);
    if (little) {
      little = _Fits(span, false);
      big = _Fits(span, true);
      if (little != big)
        return new(data, big);
    }

    throw new InvalidDataException("DXV frame sizes do not establish an unambiguous byte order.");
  }
}

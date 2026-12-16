using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CelestialDxv;

/// <summary>Reads the size-prefixed opaque frame records of the Celestial Impact intro.</summary>
public sealed class CelestialDxvContainer : IVideoContainerReader<CelestialDxvContainer> {

  internal const int MaximumCompressedFrameSize = 282344;
  private const int _EXPANDED_FRAME_SIZE = 141172;

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("DXV ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly uint _count;

  private CelestialDxvContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    this._count = BinaryPrimitives.ReadUInt32LittleEndian(data.Span);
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
      if (!_TryFrame(container._data.Span, at, out var length))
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

  /// <summary>Expands a complete compressed frame record, including the palette and unknown fields.</summary>
  /// <remarks>The published description does not establish control-bit polarity. Return only an
  /// interpretation that exactly fills the documented record and consumes the entire payload.
  /// This does not assign a picture or palette layout to the result.</remarks>
  public static byte[] ExpandFrame(ReadOnlySpan<byte> payload) {
    if (payload.IsEmpty || payload.Length > MaximumCompressedFrameSize)
      throw new InvalidDataException("DXV compressed frame length is outside the documented record bounds.");

    var first = new byte[_EXPANDED_FRAME_SIZE];
    var second = new byte[_EXPANDED_FRAME_SIZE];
    var highRepeat = _TryExpand(payload, first, true);
    var lowRepeat = _TryExpand(payload, second, false);
    if (highRepeat && lowRepeat && !first.AsSpan().SequenceEqual(second))
      throw new InvalidDataException("DXV RLE control polarity is ambiguous for this record.");
    if (highRepeat)
      return first;
    if (lowRepeat)
      return second;
    throw new InvalidDataException("DXV RLE does not expand to a complete frame record.");
  }

  private static bool _TryExpand(ReadOnlySpan<byte> source, Span<byte> destination, bool highMeansRepeat) {
    var input = 0;
    var output = 0;
    while (input < source.Length) {
      var control = source[input++];
      var count = control & 0x7f;
      if (count == 0 || count > destination.Length - output)
        return false;
      var repeat = ((control & 0x80) != 0) == highMeansRepeat;
      var consumed = repeat ? 1 : count;
      if (consumed > source.Length - input)
        return false;
      var target = destination.Slice(output, count);
      if (repeat)
        target.Fill(source[input]);
      else
        source.Slice(input, count).CopyTo(target);
      input += consumed;
      output += count;
    }
    return output == destination.Length;
  }

  private static bool _TryFrame(ReadOnlySpan<byte> data, int at, out int length) {
    length = 0;
    if (at > data.Length - 4)
      return false;
    var size = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
    if (size == 0 || size > MaximumCompressedFrameSize || size > (uint)(data.Length - at - 4))
      return false;
    length = (int)size;
    return true;
  }

  private static CelestialDxvContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(data.Span) == 0)
      throw new InvalidDataException("DXV requires a nonzero 32-bit frame count.");
    return new(data);
  }
}

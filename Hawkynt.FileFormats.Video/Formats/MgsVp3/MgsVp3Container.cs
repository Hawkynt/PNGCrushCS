using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.MgsVp3;

/// <summary>Extracted Metal Gear Solid: The Twin Snakes VP3 movie chunks (MGSTS).</summary>
/// <remarks>
/// The first 80-byte chunk describes the video; subsequent 16-byte-aligned chunks carry single
/// frames. Packet slices exclude the padding. Timing follows the binary32 rate and frame ordinal;
/// the format has no separate seek table. Unknown codec tags are retained, and only VP3 key flags
/// are inferred. This is a read-only container, not a game archive reader.
/// Layout adapted from FFmpeg's LGPL-2.1-or-later mgsts demuxer (Paul B Mahol, 2012).
/// </remarks>
[FormatMimeType("video/x-mgsts")]
[FormatDetectionPriority(20)]
public sealed class MgsVp3Container : IVideoContainerReader<MgsVp3Container> {

  private const int _HEADER_SIZE = 80;
  private const int _PREFIX_SIZE = 16;
  private const uint _CHUNK_TYPE = 14;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly MediaStreamInfo _stream;

  private MgsVp3Container(ReadOnlyMemory<byte> data, MediaStreamInfo stream) {
    this._data = data;
    this._stream = stream;
  }

  public static string PrimaryExtension => ".vp3";
  public static string[] FileExtensions => [".vp3"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= _PREFIX_SIZE
       && _Word(header, 0) == _CHUNK_TYPE && _Word(header, 4) == _HEADER_SIZE
       && _Word(header, 12) == 52 ? true : null;

  public static MgsVp3Container FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static MgsVp3Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static MgsVp3Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return _Open(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MgsVp3Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return [container._stream];
  }

  public static VideoMetadata Metadata(MgsVp3Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var stream = container._stream;
    var timeBase = stream.TimeBase;
    var ticks = (Int128)stream.DeclaredFrameCount.GetValueOrDefault() * timeBase.Numerator
                * TimeSpan.TicksPerSecond / timeBase.Denominator;
    return new() {
      Duration = ticks <= long.MaxValue ? TimeSpan.FromTicks((long)ticks) : null,
      Streams = [new(0, MediaStreamKind.Video, stream.Codec)],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(MgsVp3Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = _HEADER_SIZE;
    var ordinal = 0L;
    var codec = container._stream.Codec;
    var vp3 = codec.EqualsIgnoringCase(CodecTag.FromCharacters("VP31"))
      || codec.EqualsIgnoringCase(CodecTag.FromCharacters("VP30"))
      || codec.EqualsIgnoringCase(CodecTag.FromCharacters("VP32"));

    while (at < data.Length) {
      if (data.Length - at < _PREFIX_SIZE)
        throw new InvalidDataException($"Truncated MGSTS frame prefix at byte {at}.");

      var prefix = data.Span.Slice(at, _PREFIX_SIZE);
      var total = _Word(prefix, 4);
      var size = _Word(prefix, 12);
      if (_Word(prefix, 0) != _CHUNK_TYPE || total < _PREFIX_SIZE || (total & 15) != 0
          || size > total - _PREFIX_SIZE)
        throw new InvalidDataException($"Invalid MGSTS frame chunk at byte {at}.");

      if (total > data.Length - at)
        throw new InvalidDataException($"Truncated MGSTS frame chunk at byte {at}: expected {total} bytes.");

      var payload = data.Slice(at + _PREFIX_SIZE, (int)size);
      yield return new(0, payload, ordinal, ordinal, Duration: 1,
        IsKeyFrame: vp3 && !payload.IsEmpty && (payload.Span[0] & 0x80) == 0);
      at += (int)total;
      ++ordinal;
    }

    if (ordinal < container._stream.DeclaredFrameCount.GetValueOrDefault())
      throw new InvalidDataException($"MGSTS ended after {ordinal} frames, before its declared frame count.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(MgsVp3Container container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  private static MgsVp3Container _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < _HEADER_SIZE || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Missing or truncated MGSTS 80-byte movie header.");

    var header = data.Span[.._HEADER_SIZE];
    var width = _Word(header, 36);
    var height = _Word(header, 40);
    if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue)
      throw new InvalidDataException($"Invalid MGSTS dimensions {width}x{height}.");

    var rate = _Rate(_Word(header, 32));
    return new(data, new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = new(_Word(header, 56)),
      Width = (int)width,
      Height = (int)height,
      DeclaredFrameCount = _Word(header, 28),
      FrameRate = rate,
      TimeBase = new(rate.Denominator, rate.Numerator),
    });
  }

  private static uint _Word(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

  // A finite positive binary32 is an integer significand times a power of two.
  // Reduce before shifting so the exact ratio fits the signed-long timing model.
  private static Rational _Rate(uint bits) {
    var exponent = (int)((bits >> 23) & 255);
    var significand = (long)(bits & 0x7fffff);
    if ((bits & 0x80000000) != 0 || exponent == 255 || (exponent == 0 && significand == 0))
      throw new InvalidDataException("Invalid MGSTS frame rate.");

    if (exponent != 0)
      significand |= 1L << 23;
    var shift = (exponent == 0 ? 1 : exponent) - 150;
    while (shift < 0 && (significand & 1) == 0) {
      significand >>= 1;
      ++shift;
    }

    if (shift < -62 || shift > 62 || (shift > 0 && significand > (long.MaxValue >> shift)))
      throw new InvalidDataException("MGSTS frame rate does not fit the timing ratio.");

    return shift < 0 ? new(significand, 1L << -shift) : new(significand << shift, 1);
  }
}

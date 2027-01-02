using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Thp;

namespace FileFormat.Mth;

/// <summary>The MTH films of <i>Super Smash Bros. Melee</i>: THP pictures without sound behind a header of their own.</summary>
/// <remarks>Read from two real films, no program being at hand that describes the header; see <c>SPEC.md</c> beside the THP container.</remarks>
[FormatMimeType("video/x-mth")]
public sealed class MthContainer : IVideoContainerReader<MthContainer> {

  internal const int HeaderSize = 64;
  internal const uint Version = 0x00080000;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly uint _frameCount, _firstFrame, _firstFrameSize, _rate;
  private readonly int _width, _height;

  private MthContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    var span = data.Span;
    if (span.Length < HeaderSize || MatchesSignature(span) != true)
      throw new InvalidDataException("No MTH header.");
    var width = ThpBytes.Read32(span, 16, false);
    var height = ThpBytes.Read32(span, 20, false);
    this._rate = ThpBytes.Read32(span, 24, false);
    this._frameCount = ThpBytes.Read32(span, 28, false);
    this._firstFrame = ThpBytes.Read32(span, 32, false);
    this._firstFrameSize = ThpBytes.Read32(span, 40, false);
    if (width is 0 or > ushort.MaxValue || height is 0 or > ushort.MaxValue || this._rate is 0 or > 1000)
      throw new InvalidDataException($"MTH states pictures of {width}x{height}, {this._rate} a second.");
    (this._width, this._height) = ((int)width, (int)height);
  }

  public static string PrimaryExtension => ".mth";
  public static string[] FileExtensions => [".mth"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && header.StartsWith("MTHP"u8) && ThpBytes.Read32(header, 4, false) == Version;

  public static MthContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static MthContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MthContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = ThpVideoDecoder.Tag, CodecId = ThpVideoDecoder.CodecId,
      Width = container._width, Height = container._height, BitsPerPixel = 12,
      FrameRate = new(container._rate, 1), TimeBase = new(1, container._rate), DeclaredFrameCount = container._frameCount,
    }];
  }

  /// <summary>Every frame behind the size of the next one, its padding included.</summary>
  /// <exception cref="InvalidDataException">The file ends before its last frame; the packets before that have been given.</exception>
  public static IEnumerable<CodedPacket> ReadPackets(MthContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Packets();
  }

  private IEnumerable<CodedPacket> _Packets() {
    long at = this._firstFrame, size = this._firstFrameSize;
    for (var frame = 0L; frame < this._frameCount; ++frame) {
      if (size <= 4)
        throw new InvalidDataException($"MTH frame {frame} has {size} bytes.");
      if (at + size > this._data.Length)
        throw new InvalidDataException($"Truncated MTH film: {frame} of {this._frameCount} frames.");
      yield return new(0, this._data.Slice((int)at + 4, (int)size - 4), frame, frame, 1, true);
      var next = ThpBytes.Read32(this._data.Span, (int)at, false);
      at += size;
      size = next;
    }
  }
}

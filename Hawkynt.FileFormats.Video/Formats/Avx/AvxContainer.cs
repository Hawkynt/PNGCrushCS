using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Avx;

/// <summary>Packet reader for the documented contiguous single-animation Jack Orlando AVX subset.</summary>
[FormatMimeType("video/x-jack-orlando-avx")]
public sealed class AvxContainer : IVideoContainerReader<AvxContainer> {

  private const int _FLX_HEADER_SIZE = 20;
  private const int _RECORD_HEADER_SIZE = 6;
  private static readonly CodecTag _VIDEO = CodecTag.FromCharacters("AVX ");
  private static readonly CodecTag _AUDIO = CodecTag.FromCharacters("AVXA");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _offset;
  private readonly ushort _frameCount;
  private readonly ushort _width;
  private readonly ushort _height;
  private readonly ushort _rate;

  private AvxContainer(ReadOnlyMemory<byte> data, int offset) {
    this._data = data;
    this._offset = offset;
    var header = data.Span[offset..];
    this._frameCount = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
    this._width = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
    this._height = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
    this._rate = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
    if (this._width == 0 || this._height == 0 || this._rate == 0)
      throw new InvalidDataException("AVX FLX geometry and frame rate must be nonzero.");
  }

  public static string PrimaryExtension => ".avx";
  public static string[] FileExtensions => [".avx"];

  private static int _SignatureOffset(ReadOnlySpan<byte> prefix)
    => prefix.Length < 4 || BinaryPrimitives.ReadUInt16LittleEndian(prefix) == 0 ? 0 : prefix[3] switch {
      8 => 0x2710C,
      16 => 0x1AECC,
      _ => 0,
    };

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var offset = _SignatureOffset(header);
    return offset != 0 && header.Length >= offset + 4 && header.Slice(offset, 4).SequenceEqual("FLX\0"u8);
  }

  internal static bool MatchesFile(Stream stream, ReadOnlySpan<byte> prefix) {
    var offset = _SignatureOffset(prefix);
    if (offset == 0 || stream.Length < offset + 4)
      return false;

    var previous = stream.Position;
    try {
      stream.Position = offset;
      Span<byte> signature = stackalloc byte[4];
      stream.ReadExactly(signature);
      return signature.SequenceEqual("FLX\0"u8);
    } finally {
      stream.Position = previous;
    }
  }

  public static AvxContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static AvxContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static AvxContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return _Open(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(AvxContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [
      new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = _VIDEO, CodecId = "avx",
        Width = container._width, Height = container._height, BitsPerPixel = 8,
        TimeBase = new Rational(1, container._rate), FrameRate = new Rational(container._rate, 1),
        DeclaredFrameCount = container._frameCount,
        ContainerPrivateData = container._data.Slice(container._offset - 8, 8 + _FLX_HEADER_SIZE),
      },
      new() {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = _AUDIO,
        CodecId = container._data.Span[3] == 8 ? "avx-pcm-preamble" : "avx-ima-adpcm-preamble",
        BitsPerSample = container._data.Span[3],
        ContainerPrivateData = container._data[..4],
      },
    ];
  }

  public static IEnumerable<CodedPacket> ReadPackets(AvxContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    yield return new(1, data.Slice(4, container._offset - 12));

    var at = container._offset + _FLX_HEADER_SIZE;
    long frame = 0;
    while (at < data.Length) {
      if (data.Length - at < _RECORD_HEADER_SIZE)
        throw new InvalidDataException($"Truncated AVX record header at byte {at}.");

      var type = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[at..]);
      var length = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(at + 2)..]);
      if (length < _RECORD_HEADER_SIZE || length > data.Length - at)
        throw new InvalidDataException($"Invalid or truncated AVX record length {length} at byte {at}.");
      if (type is not (0 or 1 or 2 or 4))
        throw new NotSupportedException($"AVX FLX record type {type} is not documented.");
      if (type == 4 && length is not (518 or 774))
        throw new NotSupportedException($"AVX palette record length {length} is not RGB565 or RGB24.");

      yield return new(0, data.Slice(at, (int)length), PresentationTimestamp: frame, DecodeTimestamp: frame,
        Duration: type == 4 ? 0 : 1);
      if (type != 4)
        ++frame;
      at += (int)length;
    }

    if (frame < container._frameCount)
      throw new InvalidDataException("AVX ended before its declared picture count.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(AvxContainer container, int streamIndex) {
    if (streamIndex == 1) {
      yield return new(1, container._data.Slice(4, container._offset - 12));
      yield break;
    }

    if (streamIndex == 0)
      foreach (var packet in ReadPackets(container))
        if (packet.StreamIndex == 0)
          yield return packet;
  }

  public static VideoMetadata Metadata(AvxContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _VIDEO), new(1, MediaStreamKind.Audio, _AUDIO)] };
  }

  private static AvxContainer _Open(ReadOnlyMemory<byte> data) {
    var offset = _SignatureOffset(data.Span);
    if (offset == 0)
      throw new NotSupportedException("AVX requires a nonzero animation count and 8-bit PCM or 16-bit IMA ADPCM depth.");
    if (data.Length < offset + _FLX_HEADER_SIZE)
      throw new InvalidDataException("Truncated AVX preamble or FLX header.");
    if (MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Missing AVX FLX signature.");
    if (BinaryPrimitives.ReadUInt16LittleEndian(data.Span) != 1)
      throw new NotSupportedException("AVX multiple FLX animations require outer block framing not yet supported.");

    return new(data, offset);
  }
}

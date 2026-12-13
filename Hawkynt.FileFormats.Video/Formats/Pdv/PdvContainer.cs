using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Pdv;

/// <summary>Playdate Video: one indexed, constant-rate stream of opaque monochrome zlib packets.</summary>
/// <remarks>Type 3 retains its length-prefixed intra image and reverse delta verbatim. See SPEC.md
/// for the wire layout and the FFmpeg interoperability boundary.</remarks>
[FormatMimeType("video/x-pdv")]
public sealed class PdvContainer : IVideoContainerReader<PdvContainer> {

  internal const int HeaderSize = 28;
  internal const uint MaxOffset = (1u << 30) - 1;
  internal static ReadOnlySpan<byte> Magic => "Playdate VID\0\0\0\0"u8;
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("PDV ");
  private static readonly byte[][] _TYPES = [[], [1], [2], [3]];

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _payloadStart;
  private readonly MediaStreamInfo _stream;

  private PdvContainer(ReadOnlyMemory<byte> data, int payloadStart, MediaStreamInfo stream) {
    this._data = data;
    this._payloadStart = payloadStart;
    this._stream = stream;
  }

  public static string PrimaryExtension => ".pdv";
  public static string[] FileExtensions => [".pdv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.StartsWith(Magic) ? true : null;

  public static PdvContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static PdvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static PdvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(PdvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [container._stream];
  }

  public static IEnumerable<CodedPacket> ReadPackets(PdvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    for (var i = 0; i < container._stream.DeclaredFrameCount!.Value; ++i)
      yield return ReadPacket(container, i);
  }

  public static IEnumerable<CodedPacket> ReadPackets(PdvContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>Reads one packet directly from the frame index without walking earlier payloads.</summary>
  public static CodedPacket ReadPacket(PdvContainer container, int frameIndex) {
    ArgumentNullException.ThrowIfNull(container);
    var count = container._stream.DeclaredFrameCount!.Value;
    if (frameIndex < 0 || frameIndex >= count)
      throw new ArgumentOutOfRangeException(nameof(frameIndex));

    var entries = container._data.Span[(HeaderSize + 4 * frameIndex)..];
    var entry = BinaryPrimitives.ReadUInt32LittleEndian(entries);
    var next = BinaryPrimitives.ReadUInt32LittleEndian(entries[4..]);
    var type = (int)(entry & 3);
    var start = entry >> 2;
    var end = next >> 2;
    if (type == 0 || end <= start || (frameIndex == count - 1 && (next & 3) != 0))
      throw new InvalidDataException($"PDV frame {frameIndex} has an invalid type or index range.");
    if (container._payloadStart + (long)end > container._data.Length)
      throw new InvalidDataException($"PDV frame {frameIndex} extends past the end of the file.");

    return new(0, container._data.Slice(container._payloadStart + (int)start, (int)(end - start)),
      frameIndex, frameIndex, 1, (type & 1) != 0, ContainerPrivateData: _TYPES[type]);
  }

  public static VideoMetadata Metadata(PdvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var stream = container._stream;
    var seconds = stream.DeclaredFrameCount!.Value / stream.FrameRate.ToDouble();
    return new() {
      Streams = [new(0, MediaStreamKind.Video, Tag)],
      Duration = seconds < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(seconds) : null,
    };
  }

  private static PdvContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize || !data.Span.StartsWith(Magic))
      throw new InvalidDataException("PDV header is truncated or has an invalid signature.");

    var header = data.Span;
    var count = BinaryPrimitives.ReadUInt16LittleEndian(header[16..]);
    if (BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) != 0)
      throw new NotSupportedException("PDV reserved header field is nonzero.");
    var fps = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(header[20..]));
    if (!TryFrameRate(fps, out var rate))
      throw new InvalidDataException("PDV frame rate is not positive, finite and representable.");
    var width = BinaryPrimitives.ReadUInt16LittleEndian(header[24..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(header[26..]);
    if (width == 0 || height == 0)
      throw new InvalidDataException("PDV dimensions must be positive.");

    var payloadStart = HeaderSize + 4 * (count + 1);
    if (data.Length < payloadStart)
      throw new InvalidDataException("PDV frame table is truncated.");
    if (count == 0 && ((BinaryPrimitives.ReadUInt32LittleEndian(header[HeaderSize..]) & 3) != 0
        || (BinaryPrimitives.ReadUInt32LittleEndian(header[HeaderSize..]) >> 2) > data.Length - payloadStart))
      throw new InvalidDataException("PDV empty frame table has an invalid terminal entry.");

    return new(data, payloadStart, new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = Tag, CodecId = "pdv",
      Width = width, Height = height, BitsPerPixel = 1, DeclaredFrameCount = count,
      FrameRate = rate, TimeBase = new(rate.Denominator, rate.Numerator),
    });
  }

  // Convert the actual binary32 value to its reduced exact ratio, without decimal rounding.
  internal static bool TryFrameRate(float fps, out Rational rate) {
    rate = Rational.Unknown;
    if (!float.IsFinite(fps) || fps <= 0)
      return false;
    var bits = BitConverter.SingleToUInt32Bits(fps);
    var exponent = (int)((bits >> 23) & 255);
    long numerator = bits & 0x7FFFFF;
    if (exponent != 0)
      numerator |= 1 << 23;
    var power = (exponent == 0 ? -126 : exponent - 127) - 23;
    while ((numerator & 1) == 0) {
      numerator >>= 1;
      ++power;
    }
    if (power < -62 || power > 62 || (power > 0 && numerator > (long.MaxValue >> power)))
      return false;
    rate = power < 0 ? new(numerator, 1L << -power) : new(numerator << power, 1);
    return true;
  }
}

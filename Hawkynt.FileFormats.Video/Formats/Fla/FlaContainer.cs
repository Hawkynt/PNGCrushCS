using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Fla;

/// <summary>Little Big Adventure V1.3 cutscene framing, including opaque game events.</summary>
[FormatMimeType("video/x-lba-fla")]
public sealed class FlaContainer : IVideoContainerReader<FlaContainer> {

  internal const int HeaderSize = 20;
  internal const int FrameHeaderSize = 6;
  internal static readonly CodecTag Codec = CodecTag.FromCharacters("fla ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _frameStart;
  private readonly uint _frameCount;

  private FlaContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    this._frameStart = ValidateHeader(data.Span);
    this._frameCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[6..]);
  }

  public static string PrimaryExtension => ".fla";
  public static string[] FileExtensions => [".fla"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 5 && header[..3].SequenceEqual("V1."u8)
       && header[3] is >= (byte)'0' and <= (byte)'9' && header[4] == 0;

  public static FlaContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static FlaContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static FlaContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  internal static int ValidateHeader(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || MatchesSignature(data) != true)
      throw new InvalidDataException("Missing or truncated Little Big Adventure FLA header.");
    if (data[3] != (byte)'3')
      throw new NotSupportedException($"FLA V1.{(char)data[3]} layout is not verified.");
    if (data[10] == 0 || BinaryPrimitives.ReadUInt16LittleEndian(data[12..]) == 0
        || BinaryPrimitives.ReadUInt16LittleEndian(data[14..]) == 0)
      throw new InvalidDataException("FLA requires positive cadence and dimensions.");

    var end = HeaderSize + 4 * BinaryPrimitives.ReadUInt16LittleEndian(data[16..]);
    if (end > data.Length)
      throw new InvalidDataException("Truncated FLA external sample reference table.");
    return end;
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(FlaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var header = container._data.Span;
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = Codec,
      CodecId = "fla",
      Width = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]),
      Height = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]),
      BitsPerPixel = 8,
      TimeBase = new Rational(1, header[10]),
      FrameRate = new Rational(header[10], 1),
      DeclaredFrameCount = container._frameCount,
      ContainerPrivateData = container._data[..container._frameStart],
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(FlaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = container._frameStart;
    for (long frame = 0; frame < container._frameCount; ++frame) {
      if (data.Length - at < FrameHeaderSize)
        throw new InvalidDataException($"Truncated FLA frame {frame} header.");
      var size = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(at + 2)..]);
      var payloadAt = at + FrameHeaderSize;
      if (size > data.Length - payloadAt)
        throw new InvalidDataException($"Truncated FLA frame {frame} payload.");

      var payload = data.Slice(payloadAt, (int)size);
      var privateData = data.Slice(at, 2);
      var key = ValidateOpcodes(payload.Span, privateData.Span[0],
        BinaryPrimitives.ReadUInt16LittleEndian(data.Span[12..]) == 320
        && BinaryPrimitives.ReadUInt16LittleEndian(data.Span[14..]) == 200);
      yield return new(0, payload, frame, frame, 1, key, ContainerPrivateData: privateData);
      at = payloadAt + (int)size;
    }

    if (at != data.Length)
      throw new InvalidDataException("Unexpected bytes after the declared FLA frames.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(FlaContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(FlaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() {
      Streams = [new(0, MediaStreamKind.Video, Codec)],
      Duration = TimeSpan.FromSeconds((double)container._frameCount / container._data.Span[10]),
    };
  }

  internal static bool ValidateOpcodes(ReadOnlySpan<byte> payload, int count, bool standardGeometry) {
    Span<bool> paletteCoverage = stackalloc bool[256];
    paletteCoverage.Clear();
    var independentPicture = false;
    var uncertain = false;
    for (var i = 0; i < count; ++i) {
      if (payload.Length < 4)
        throw new InvalidDataException("Truncated FLA opcode header.");
      var type = payload[0];
      var size = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
      payload = payload[4..];
      if (size > payload.Length)
        throw new InvalidDataException("Truncated FLA opcode body.");

      var body = payload[..size];
      switch (type) {
        case 1:
          if (body.Length < 4)
            throw new InvalidDataException("Truncated FLA palette header.");
          var colors = BinaryPrimitives.ReadUInt16LittleEndian(body);
          var first = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
          if (first + colors > 256 || body.Length < 4 + 3 * colors)
            throw new InvalidDataException("Invalid FLA palette range or length.");
          paletteCoverage.Slice(first, colors).Fill(true);
          break;
        case 2 or 3 or 4 or 5 or 6:
          break;
        case 7:
          independentPicture |= standardGeometry;
          break;
        case 8:
          if (standardGeometry)
            independentPicture |= FlaPictureRows.Process(body, Span<byte>.Empty, 320, 0, 200, delta: false);
          break;
        case 9 or 16:
          independentPicture |= standardGeometry && body.Length >= 64000;
          break;
        default:
          uncertain = true;
          break;
      }

      payload = payload[size..];
    }

    return !paletteCoverage.Contains(false) && independentPicture && !uncertain;
  }
}

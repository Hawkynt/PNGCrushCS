using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CrusadeFpk;

/// <summary>Crusade FPK V1.0 frame records, kept opaque for packet-copy remuxing.</summary>
[FormatMimeType("video/x-crusade-fpk")]
public sealed class CrusadeFpkContainer : IVideoContainerReader<CrusadeFpkContainer> {

  internal const int HEADER_SIZE = 12;
  internal const int RECORD_HEADER_SIZE = 12;
  internal static readonly CodecTag Codec = CodecTag.FromCharacters("fpk ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly ushort _frameCount;
  private readonly ushort _rate;

  private CrusadeFpkContainer(ReadOnlyMemory<byte> data) {
    if (data.Length < HEADER_SIZE)
      throw new InvalidDataException("Truncated Crusade FPK file header.");
    if (MatchesSignature(data.Span) != true)
      throw new NotSupportedException("Expected Crusade FPK_V1.0 signature.");

    this._data = data;
    this._frameCount = ReadWord(data.Span, 8);
    this._rate = ReadWord(data.Span, 10);
    if (this._rate == 0)
      throw new InvalidDataException("Crusade FPK frame rate must be positive.");
  }

  public static string PrimaryExtension => ".fpk";
  public static string[] FileExtensions => [".fpk"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && header[..8].SequenceEqual("FPK_V1.0"u8) ? true : null;

  public static CrusadeFpkContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static CrusadeFpkContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static CrusadeFpkContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CrusadeFpkContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data.Span;
    var hasHeader = container._frameCount != 0 && data.Length >= HEADER_SIZE + RECORD_HEADER_SIZE;
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = Codec,
      CodecId = "fpk",
      Width = hasHeader ? ReadWord(data, HEADER_SIZE + 4) : 0,
      Height = hasHeader ? ReadWord(data, HEADER_SIZE + 6) : 0,
      BitsPerPixel = 8,
      TimeBase = new Rational(1, container._rate),
      FrameRate = new Rational(container._rate, 1),
      DeclaredFrameCount = container._frameCount,
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(CrusadeFpkContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var at = HEADER_SIZE;
    var data = container._data;
    for (var index = 0; index < container._frameCount; ++index) {
      var length = RecordLength(data.Span[at..]);
      yield return new(0, data.Slice(at, length), index, index, 1);
      at += length;
    }

    if (at != data.Length)
      throw new InvalidDataException("Unexpected bytes after the declared Crusade FPK frames.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(CrusadeFpkContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(CrusadeFpkContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() {
      Streams = [new(0, MediaStreamKind.Video, Codec)],
      Duration = new Rational(1, container._rate).Scale(container._frameCount),
    };
  }

  internal static ushort ReadWord(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

  // The documented palette, opcode and colour streams are bounded by the record header.
  // See crusade-fpk-spec.md for the unverified aspects of their layout.
  internal static int RecordLength(ReadOnlySpan<byte> record) {
    if (record.Length < RECORD_HEADER_SIZE)
      throw new InvalidDataException("Truncated Crusade FPK frame header.");

    var flags = ReadWord(record, 0);
    if ((flags & ~0x17) != 0)
      throw new NotSupportedException($"Unknown Crusade FPK flags 0x{flags:X4}.");

    var opcodes = ReadWord(record, 8);
    var colours = ReadWord(record, 10);
    if ((flags & 0x10) == 0 && (opcodes != 0 || colours != 0 || (flags & 3) != 0))
      throw new InvalidDataException("Crusade FPK record has stream data without its data flag.");

    var length = RECORD_HEADER_SIZE + ((flags & 4) != 0 ? 255 * 3 : 0) + opcodes + colours;
    if (length > record.Length)
      throw new InvalidDataException("Truncated Crusade FPK frame payload.");
    return length;
  }
}

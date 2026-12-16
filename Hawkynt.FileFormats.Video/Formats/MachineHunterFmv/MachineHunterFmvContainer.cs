using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.MachineHunterFmv;

/// <summary>Machine Hunter's paletted AFMV animation, with its initial palette and coded frame packets.</summary>
[FormatMimeType("video/x-machine-hunter-fmv")]
[FormatDetectionPriority(10)]
public sealed class MachineHunterFmvContainer : IVideoContainerReader<MachineHunterFmvContainer> {

  internal const int HeaderSize = 776;
  internal const int PrivateHeaderSize = 770;
  internal static readonly CodecTag Codec = CodecTag.FromCharacters("AFMV");

  private readonly ReadOnlyMemory<byte> _data;
  private MachineHunterFmvContainer(ReadOnlyMemory<byte> data) => this._data = data;

  public int FrameCount => BinaryPrimitives.ReadUInt16LittleEndian(this._data.Span[4..]);
  public byte BackgroundIndex => this._data.Span[6];
  public ReadOnlyMemory<byte> Palette => this._data.Slice(7, 768);

  public static string PrimaryExtension => ".fmv";
  public static string[] FileExtensions => [".fmv"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => header.StartsWith("AFMV"u8);

  public static MachineHunterFmvContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static MachineHunterFmvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < HeaderSize || MatchesSignature(data) != true)
      throw new InvalidDataException("Machine Hunter FMV needs an AFMV signature and its complete 776-byte header.");

    return new(data);
  }

  public static MachineHunterFmvContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MachineHunterFmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = Codec,
      CodecId = "mh-fmv",
      BitsPerPixel = 8,
      DeclaredFrameCount = container.FrameCount,
      CodecPrivateData = container._data.Slice(6, PrivateHeaderSize),
    }];
  }

  public static VideoMetadata Metadata(MachineHunterFmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, Codec)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(MachineHunterFmvContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = HeaderSize;
    for (var frame = 0; frame < container.FrameCount; ++frame) {
      var length = PacketLength(data.Span[at..]);
      yield return new(0, data.Slice(at, length), frame, frame, 1, frame == 0);
      at += length;
    }

    if (at != data.Length)
      throw new InvalidDataException("Machine Hunter FMV has trailing data after its declared frames.");
  }

  internal static int PacketLength(ReadOnlySpan<byte> data) {
    if (data.Length < 8)
      throw new InvalidDataException("Truncated Machine Hunter FMV frame header.");

    var size = BinaryPrimitives.ReadUInt32LittleEndian(data);
    if (size > (uint)(data.Length - 8))
      throw new InvalidDataException("Truncated Machine Hunter FMV frame payload.");

    var quadCount = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    var payload = data.Slice(8, (int)size);
    if (quadCount > (uint)(payload.Length / 4))
      throw new InvalidDataException("Machine Hunter FMV opcode count exceeds its payload.");

    var cursor = 0;
    for (uint quad = 0; quad < quadCount; ++quad) {
      if (payload.Length - cursor < 4)
        throw new InvalidDataException("Truncated Machine Hunter FMV opcode quad.");

      var literals = 4 * (payload[cursor + 1] + payload[cursor + 3]);
      cursor += 4;
      if (literals > payload.Length - cursor)
        throw new InvalidDataException("Truncated Machine Hunter FMV literal run.");

      cursor += literals;
    }

    if (cursor != payload.Length)
      throw new InvalidDataException("Machine Hunter FMV frame contains bytes outside its opcode quads.");

    return 8 + (int)size;
  }
}

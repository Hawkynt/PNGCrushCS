using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.DwarfCmv;

/// <summary>Bay 12's column-major CP437 movie grids, with optional external sound triggers.</summary>
public sealed class DwarfCmvContainer : IVideoContainerReader<DwarfCmvContainer> {
  internal const int MaxCells = 262144;
  internal const int MaxOuterBytes = 256 * 1024 * 1024;
  private readonly byte[] _data;
  private readonly int _headerLength;
  private readonly bool _wrapped;

  private DwarfCmvContainer(byte[] data, bool wrapped) {
    this._data = data;
    this._wrapped = wrapped;
    this._headerLength = HeaderLength(data);
  }

  /// <summary>The tag for an uncompressed character plane followed by an attribute plane.</summary>
  public static CodecTag VideoCodec => CodecTag.FromCharacters("CMV ");
  public static string PrimaryExtension => ".cmv";
  public static string[] FileExtensions => [".cmv", ".ccmv"];

  internal static bool ValidHeader(ReadOnlySpan<byte> data) {
    if (data.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(data) is not (10000 or 10001 or 10005))
      return false;
    var cols = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    var rows = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
    return cols != 0 && rows != 0 && (ulong)cols * rows <= MaxCells;
  }

  private static bool _ZlibHeader(ReadOnlySpan<byte> data)
    => data.Length >= 2 && (data[0] & 15) == 8 && (data[0] >> 4) <= 7
       && (data[1] & 32) == 0 && ((data[0] << 8) | data[1]) % 31 == 0;

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (ValidHeader(header))
      return true;
    if (!_ZlibHeader(header))
      return false;
    try {
      using var input = new MemoryStream(header.ToArray(), false);
      using var zlib = new ZLibStream(input, CompressionMode.Decompress);
      Span<byte> plain = stackalloc byte[16];
      return zlib.ReadAtLeast(plain, plain.Length, false) == plain.Length && ValidHeader(plain);
    } catch (InvalidDataException) {
      return false;
    } catch (IOException) {
      return false;
    }
  }

  internal static int HeaderLength(ReadOnlySpan<byte> data) {
    if (!ValidHeader(data))
      throw new InvalidDataException("CMV version or grid geometry is unsupported.");
    if (BinaryPrimitives.ReadUInt32LittleEndian(data) != 10001)
      return 16;
    if (data.Length < 20)
      throw new InvalidDataException("CMV sound count is truncated.");
    var count = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
    var length = 20L + 50L * count + 3200 * 4;
    if (length > data.Length)
      throw new InvalidDataException("CMV sound names or timing table is truncated.");
    return (int)length;
  }

  public static DwarfCmvContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static DwarfCmvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (ValidHeader(data))
      return new(data, false);
    if (!_ZlibHeader(data))
      throw new InvalidDataException("Not a CMV or CCMV header.");
    using var source = new MemoryStream(data, false);
    using var zlib = new ZLibStream(source, CompressionMode.Decompress);
    using var plain = new MemoryStream();
    var buffer = new byte[8192];
    int read;
    while ((read = zlib.Read(buffer)) != 0) {
      if (plain.Length + read > MaxOuterBytes)
        throw new InvalidDataException("CCMV exceeds the outer expansion limit.");
      plain.Write(buffer, 0, read);
    }
    return new(plain.ToArray(), true);
  }

  public static DwarfCmvContainer FromFile(FileInfo file) => FromBytes(File.ReadAllBytes(file.FullName));

  public static IReadOnlyList<MediaStreamInfo> Streams(DwarfCmvContainer container) {
    var header = container._data.AsSpan();
    var ticks = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
    if (ticks == 0)
      ticks = 2;
    var privateData = new byte[container._headerLength + 1];
    privateData[0] = container._wrapped ? (byte)1 : (byte)0;
    header[..container._headerLength].CopyTo(privateData.AsSpan(1));
    return [new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec,
      Width = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) * 8,
      Height = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) * 12,
      TimeBase = new Rational(ticks, 100), FrameRate = new Rational(100, ticks),
      ContainerPrivateData = privateData,
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(DwarfCmvContainer container) {
    var data = container._data;
    var cells = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)) *
                (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
    var at = container._headerLength;
    long frame = 0;
    while (at < data.Length) {
      if (data.Length - at < 4)
        throw new InvalidDataException("Truncated CMV chunk length.");
      var size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
      at += 4;
      if (size < 6 || size > data.Length - at)
        throw new InvalidDataException("Invalid CMV compressed chunk length.");
      using var source = new MemoryStream(data, at, (int)size, false);
      using var zlib = new ZLibStream(source, CompressionMode.Decompress);
      var count = 0;
      while (true) {
        var grid = new byte[cells * 2];
        var read = zlib.ReadAtLeast(grid, grid.Length, false);
        if (read == 0)
          break;
        if (read != grid.Length || ++count > 200)
          throw new InvalidDataException("CMV chunk has an incomplete grid or more than 200 grids.");
        yield return new(0, grid, frame, frame, 1, true);
        ++frame;
      }
      if (count == 0)
        throw new InvalidDataException("Empty CMV frame chunk.");
      at += (int)size;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(DwarfCmvContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(DwarfCmvContainer container)
    => new() { Streams = [new(0, MediaStreamKind.Video, VideoCodec)] };
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Gav;

/// <summary>GTE Vantage animation: independent, paletted video frames.</summary>
/// <remarks>See SPEC.md for the documented layout and the provisional frame-length convention.
/// Companion indexes are not interpreted; seeking scans the main file.</remarks>
[FormatMimeType("video/x-gav")]
public sealed class GavContainer : IVideoContainerReader<GavContainer> {

  internal const int HeaderSize = 784;
  internal const int PaletteSize = 768;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("gav ");

  public required ReadOnlyMemory<byte> Data { get; init; }
  public required uint FrameCount { get; init; }
  public required int FramesPerSecond { get; init; }
  public required int Width { get; init; }
  public required int Height { get; init; }
  public required bool HasLocalPalettes { get; init; }

  public static string PrimaryExtension => ".gav";
  public static string[] FileExtensions => [".gav"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..4].SequenceEqual("GAV "u8) ? true : null;

  public static GavContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static GavContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < HeaderSize || MatchesSignature(data) != true)
      throw new InvalidDataException("GAV requires a complete 784-byte header and the GAV signature.");

    var header = data.AsSpan();
    var fps = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
    if (fps == 0 || width == 0 || height == 0)
      throw new InvalidDataException("GAV frame rate and picture dimensions must be positive.");

    return new() {
      Data = data,
      FrameCount = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]),
      FramesPerSecond = fps,
      Width = width,
      Height = height,
      HasLocalPalettes = header[14] != 0,
    };
  }

  public static GavContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(GavContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var configuration = new byte[PaletteSize + 1];
    configuration[0] = container.Data.Span[14];
    container.Data.Span.Slice(16, PaletteSize).CopyTo(configuration.AsSpan(1));
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = VideoCodec,
      CodecId = "gav",
      Width = container.Width,
      Height = container.Height,
      BitsPerPixel = 8,
      TimeBase = new(1, container.FramesPerSecond),
      FrameRate = new(container.FramesPerSecond, 1),
      DeclaredFrameCount = container.FrameCount,
      CodecPrivateData = configuration,
      ContainerPrivateData = container.Data.Slice(15, 1),
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(GavContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var at = HeaderSize;
    for (long frame = 0; frame < container.FrameCount; ++frame) {
      if (container.Data.Length - at < 4)
        throw new InvalidDataException($"GAV frame {frame} has no complete length field.");

      var size = BinaryPrimitives.ReadUInt32LittleEndian(container.Data.Span[at..]);
      at += 4;
      var minimum = container.HasLocalPalettes ? PaletteSize + 1 : 1;
      if (size < (uint)minimum || size > (uint)(container.Data.Length - at))
        throw new InvalidDataException($"GAV frame {frame} declares {size} bytes, outside the available frame payload.");

      yield return new(0, container.Data.Slice(at, (int)size), frame, frame, 1, true);
      at += (int)size;
    }

    if (at != container.Data.Length)
      throw new InvalidDataException("GAV contains data beyond its declared frame count.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(GavContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>Finds an independent frame by scanning the lengths, without decoding previous frames.</summary>
  public static CodedPacket ReadPacketAt(GavContainer container, long frameIndex) {
    ArgumentNullException.ThrowIfNull(container);
    if (frameIndex < 0 || frameIndex >= container.FrameCount)
      throw new ArgumentOutOfRangeException(nameof(frameIndex));

    foreach (var packet in ReadPackets(container))
      if (packet.PresentationTimestamp == frameIndex)
        return packet;

    throw new InvalidDataException("The GAV frame is missing.");
  }

  public static VideoMetadata Metadata(GavContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() {
      Duration = new Rational(1, container.FramesPerSecond).Scale(container.FrameCount),
      Streams = [new(0, MediaStreamKind.Video, VideoCodec)],
    };
  }
}

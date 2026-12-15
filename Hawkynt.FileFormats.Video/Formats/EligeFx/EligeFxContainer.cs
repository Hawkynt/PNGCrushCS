using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.EligeFx;

/// <summary>Elige Tu Muerte FX animation, with opaque RLE packets and the original file header.</summary>
/// <remarks>Only the documented ordinary frame commands are supported; update-mask framing is not established.</remarks>
[FormatMimeType("video/x-etmfx")]
[FormatDetectionPriority(110)]
public sealed class EligeFxContainer : IVideoContainerReader<EligeFxContainer> {

  internal const int HeaderSize = 32;
  internal static readonly CodecTag Codec = CodecTag.FromCharacters("fx  ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly uint _length;

  private EligeFxContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    this._length = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[16..]);
  }

  /// <summary>The extension shared with, but unrelated to, QuickTime.</summary>
  public static string PrimaryExtension => ".mov";
  public static string[] FileExtensions => [".mov"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= HeaderSize && header[..2].SequenceEqual("FX"u8)
      && BinaryPrimitives.ReadUInt16LittleEndian(header[6..]) != 0
      && BinaryPrimitives.ReadUInt16LittleEndian(header[8..]) != 0
      && BinaryPrimitives.ReadUInt32LittleEndian(header[16..]) >= HeaderSize;

  public static EligeFxContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static EligeFxContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (!MatchesSignature(data).GetValueOrDefault())
      throw new InvalidDataException("Invalid or truncated Elige Tu Muerte FX header.");

    var container = new EligeFxContainer(data);
    if (container._length < data.Length)
      throw new InvalidDataException("FX has bytes beyond its declared file size.");

    return container;
  }

  public static EligeFxContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(EligeFxContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var header = container._data[..HeaderSize];
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = Codec,
      CodecId = "fx",
      Width = BinaryPrimitives.ReadUInt16LittleEndian(header.Span[6..]),
      Height = BinaryPrimitives.ReadUInt16LittleEndian(header.Span[8..]),
      BitsPerPixel = 8,
      ContainerPrivateData = header,
    }];
  }

  public static VideoMetadata Metadata(EligeFxContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, Codec)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(EligeFxContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = HeaderSize;
    while (at < data.Length) {
      var size = EligeFxFraming.FrameLength(data.Span[at..]);
      yield return new(0, data.Slice(at, size));
      at += size;
    }

    if (container._length > data.Length)
      throw new InvalidDataException("FX ends before its declared file size.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(EligeFxContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];
}

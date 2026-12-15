using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DarkMoonUm;

/// <summary>Headerless Dark Moon UM video with a complete VGA palette per frame.</summary>
public sealed class DarkMoonUmContainer : IVideoContainerReader<DarkMoonUmContainer> {

  internal const int Width = 256;
  internal const int Height = 128;
  internal const int PixelBytes = Width * Height;
  internal const int RecordBytes = PixelBytes + 256 * 3;
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("UM  ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly MediaStreamInfo[] _streams;

  private DarkMoonUmContainer(ReadOnlyMemory<byte> data) {
    if (data.IsEmpty)
      throw new InvalidDataException("Dark Moon UM requires at least one frame record.");

    this._data = data;
    this._streams = [new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = Tag, CodecId = "um",
      Width = Width, Height = Height, BitsPerPixel = 8,
      DeclaredFrameCount = data.Length / RecordBytes,
    }];
  }

  public static string PrimaryExtension => ".um";
  public static string[] FileExtensions => [".um"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => null;
  public static DarkMoonUmContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static DarkMoonUmContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static DarkMoonUmContainer FromFile(FileInfo file) => FromBytes(File.ReadAllBytes(file.FullName));

  public static IReadOnlyList<MediaStreamInfo> Streams(DarkMoonUmContainer container) => container._streams;

  public static IEnumerable<CodedPacket> ReadPackets(DarkMoonUmContainer container) {
    var data = container._data;
    var offset = 0;
    while (data.Length - offset >= RecordBytes) {
      yield return new(0, data.Slice(offset, RecordBytes), IsKeyFrame: true);
      offset += RecordBytes;
    }

    if (offset != data.Length)
      throw new InvalidDataException($"Truncated Dark Moon UM frame at byte {offset}.");
  }
}

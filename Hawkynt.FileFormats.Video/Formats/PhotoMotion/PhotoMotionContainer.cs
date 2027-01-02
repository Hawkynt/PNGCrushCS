using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Codecs.PhotoMotion;
using FileFormat.Core;

namespace FileFormat.PhotoMotion;

/// <summary>IBM PhotoMotion films, also known as American Laser Games MM: chunks of pictures, palettes and eight-bit sound.</summary>
/// <remarks>
/// Converted from FFmpeg <c>libavformat/mm.c</c> (Peter Ross, 2006; LGPL-2.1-or-later); see <c>SPEC.md</c> and
/// <c>THIRD-PARTY-NOTICE.PhotoMotion.txt</c>.
/// </remarks>
[FormatMimeType("video/x-photomotion")]
public sealed class PhotoMotionContainer : IVideoContainerReader<PhotoMotionContainer> {

  internal static readonly CodecTag AudioCodec = new(1); // WAVE_FORMAT_PCM, unsigned at 8 bits.

  internal const int CountAt = 6, RateAt = 8, ModeAt = 10, WidthAt = 12, HeightAt = 14, TypesAt = 16;
  internal const int VgaMode = 0x13, FastestRate = 60;
  private const int _SHORTEST_HEADER = 22, _LONGEST_HEADER = 26, _LARGEST_SIDE = 2048;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly List<(int Start, int End, ushort Type)> _chunks = [];
  private readonly int _rate, _pictures;
  private readonly ushort _soundType;
  private readonly bool _isCutOff;

  private PhotoMotionContainer(ReadOnlyMemory<byte> data) {
    var file = data.Span;
    if (MatchesSignature(file) != true)
      throw new InvalidDataException("Invalid or truncated PhotoMotion header.");

    this._data = data;
    this._rate = _U16(file, RateAt);
    for (var at = HeaderLength(file); at < file.Length;) {
      if (file.Length - at < PhotoMotionChunk.PreambleSize
          || BinaryPrimitives.ReadUInt32LittleEndian(file[(at + 2)..]) > file.Length - at - PhotoMotionChunk.PreambleSize) {
        this._isCutOff = true;
        break;
      }

      var type = _U16(file, at);
      var end = at + PhotoMotionChunk.PreambleSize + (int)BinaryPrimitives.ReadUInt32LittleEndian(file[(at + 2)..]);
      this._chunks.Add((at, end, type));
      at = end;
      if (PhotoMotionChunk.IsPicture(type))
        ++this._pictures;
      else if (this._soundType == 0 && (type is PhotoMotionChunk.Sound8000 or PhotoMotionChunk.Sound11025))
        this._soundType = type;
    }
  }

  public static string PrimaryExtension => ".mm";
  public static string[] FileExtensions => [".mm", ".mmm"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= TypesAt && _U16(header, 0) == PhotoMotionChunk.Header
      && BinaryPrimitives.ReadUInt32LittleEndian(header[2..]) is >= _SHORTEST_HEADER and <= _LONGEST_HEADER and var length && (length & 1) == 0
      && header.Length >= PhotoMotionChunk.PreambleSize + length
      && _U16(header, RateAt) is > 0 and <= FastestRate && _U16(header, ModeAt) == VgaMode
      && _IsSide(_U16(header, WidthAt)) && _IsSide(_U16(header, HeightAt));

  public static PhotoMotionContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static PhotoMotionContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static PhotoMotionContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(PhotoMotionContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var file = container._data.Span;
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = PhotoMotionVideoDecoder.Tag, CodecId = PhotoMotionVideoDecoder.CodecId,
      Width = _U16(file, WidthAt), Height = _U16(file, HeightAt), BitsPerPixel = 8,
      TimeBase = new(1, container._rate), FrameRate = new(container._rate, 1), DeclaredFrameCount = container._pictures,
      ContainerPrivateData = container._HeaderAndTail(),
    };
    var rate = RateOf(container._soundType);
    return container._soundType == 0 ? [video] : [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec, CodecId = "pcm_u8",
      SampleRate = rate, Channels = 1, BitsPerSample = 8, TimeBase = new(1, rate),
    }];
  }

  public static VideoMetadata Metadata(PhotoMotionContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() {
      Duration = TimeSpan.FromTicks(container._pictures * TimeSpan.TicksPerSecond / container._rate),
      Streams = [.. Streams(container).Select(static s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec))],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(PhotoMotionContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk(null);
  }

  public static IEnumerable<CodedPacket> ReadPackets(PhotoMotionContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return streamIndex is 0 or 1 ? container._Walk(streamIndex) : [];
  }

  internal static int RateOf(ushort soundType) => soundType == PhotoMotionChunk.Sound11025 ? 11025 : 8000;

  internal static int HeaderLength(ReadOnlySpan<byte> header)
    => PhotoMotionChunk.PreambleSize + (int)BinaryPrimitives.ReadUInt32LittleEndian(header[2..]);

  /// <summary>Palettes go with the picture they precede; chunks without a meaning here are kept with the packet they precede.</summary>
  private IEnumerable<CodedPacket> _Walk(int? streamIndex) {
    List<(int Start, int End, ushort Type)> palettes = [], others = [];
    long picture = 0, sample = 0;
    foreach (var chunk in this._chunks) {
      if (PhotoMotionChunk.IsPalette(chunk.Type))
        palettes.Add(chunk);
      else if (PhotoMotionChunk.IsPicture(chunk.Type)) {
        // Only a raw picture with its palette, or the first one, needs nothing from before.
        var isKey = picture == 0 || (chunk.Type == PhotoMotionChunk.Raw && palettes.Count > 0);
        if (streamIndex is null or 0)
          yield return new(0, this._Join([.. palettes, chunk]), picture, picture, 1, isKey, ContainerPrivateData: this._Join(others));
        ++picture;
        palettes.Clear();
        others.Clear();
      } else if (chunk.Type == this._soundType) {
        var length = chunk.End - chunk.Start - PhotoMotionChunk.PreambleSize;
        if (streamIndex is null or 1)
          yield return new(1, this._data.Slice(chunk.Start + PhotoMotionChunk.PreambleSize, length), sample, sample, length, true, ContainerPrivateData: this._Join(others));
        sample += length;
        others.Clear();
      } else
        others.Add(chunk);
    }

    if (this._isCutOff)
      throw new InvalidDataException($"The PhotoMotion film is cut off after {picture} pictures.");
  }

  /// <summary>The header chunk, and the chunks behind the last packet.</summary>
  private ReadOnlyMemory<byte> _HeaderAndTail() {
    var last = this._chunks.FindLastIndex(c => PhotoMotionChunk.IsPicture(c.Type) || c.Type == this._soundType);
    return this._Join([(0, HeaderLength(this._data.Span), PhotoMotionChunk.Header), .. this._chunks.Skip(last + 1)]);
  }

  private ReadOnlyMemory<byte> _Join(List<(int Start, int End, ushort Type)> chunks) {
    if (chunks.Count < 2)
      return chunks.Count == 0 ? default : this._data[chunks[0].Start..chunks[0].End];

    var result = new byte[chunks.Sum(static c => c.End - c.Start)];
    var at = 0;
    foreach (var (start, end, _) in chunks) {
      this._data.Span[start..end].CopyTo(result.AsSpan(at));
      at += end - start;
    }

    return result;
  }

  private static bool _IsSide(int value) => value is > 0 and <= _LARGEST_SIDE && (value & 1) == 0;
  private static ushort _U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
}

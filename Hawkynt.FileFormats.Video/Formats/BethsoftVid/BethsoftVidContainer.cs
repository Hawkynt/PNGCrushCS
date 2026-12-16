using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.BethsoftVid;

/// <summary>Version-two Bethesda VID, with paletted RLE pictures and unsigned mono PCM.</summary>
[FormatMimeType("video/x-bethsoft-vid")]
[FormatMagicBytes([0x56, 0x49, 0x44, 0, 2])]
public sealed class BethsoftVidContainer : IVideoContainerReader<BethsoftVidContainer> {
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("VID\0");
  internal static readonly CodecTag AudioCodec = new(1);
  internal const int DefaultRate = 11111;
  private readonly ReadOnlyMemory<byte> _data;
  internal int Width { get; }
  internal int Height { get; }
  private int Delay => Read16(this._data.Span, 11);

  private BethsoftVidContainer(ReadOnlyMemory<byte> data) {
    if (data.Length < 15 || !_IsVersionTwo(data.Span))
      throw new InvalidDataException("Invalid Bethesda VID version-two header.");
    this._data = data;
    this.Width = Read16(data.Span, 7);
    this.Height = Read16(data.Span, 9);
    if (this.Width == 0 || this.Height == 0 || (long)this.Width * this.Height > int.MaxValue)
      throw new InvalidDataException("Invalid Bethesda VID dimensions.");
  }

  public static string PrimaryExtension => ".vid";
  public static string[] FileExtensions => [".vid"];
  private static bool _IsVersionTwo(ReadOnlySpan<byte> header)
    => header.Length >= 5 && header[..5].SequenceEqual("VID\0\x02"u8);

  // Noctropolis and other Access VID movies share the tag and version; FFmpeg documents the final
  // header word of a Bethesda movie as always 14, so detection also requires it. Opening a file
  // explicitly stays as lenient as FFmpeg's reader, which ignores that word. The refusal is a firm
  // false so that the magic-byte attribute does not claim the movie after all.
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 15 || !_IsVersionTwo(header))
      return null;
    return Read16(header, 13) == 14;
  }
  public static BethsoftVidContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());
  public static BethsoftVidContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }
  public static BethsoftVidContainer FromFile(FileInfo file) => FromBytes(File.ReadAllBytes(file.FullName));

  internal static int Read16(ReadOnlySpan<byte> data, int at) {
    Require(data, at, 2);
    return BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
  }

  internal static void Require(ReadOnlySpan<byte> data, int at, int length) {
    if (at < 0 || length < 0 || at > data.Length - length)
      throw new InvalidDataException("Truncated Bethesda VID block.");
  }

  internal static bool IsPicture(byte type) => type is 1 or 3 or 4;
  internal static int Rate(byte timeConstant) => 1000000 / (256 - timeConstant);

  // The RLE grammar determines packet boundaries, not decoded pixel values.
  internal static int PictureEnd(ReadOnlySpan<byte> data, int at, byte type, int width, int height) {
    var limit = width * height;
    if (type == 4) {
      var row = Read16(data, at);
      if (row >= height)
        throw new InvalidDataException("Bethesda VID row offset is outside the picture.");
      limit -= row * width;
      at += 2;
    }

    var pixels = 0;
    while (true) {
      Require(data, at, 1);
      var code = data[at++];
      if (code == 0)
        return at;
      var count = code & 127;
      if (count > limit - pixels)
        throw new InvalidDataException("Bethesda VID run exceeds the picture.");
      var length = code < 128 ? count : type == 3 ? 1 : 0;
      Require(data, at, length);
      at += length;
      pixels += count;
      // The reference demuxer permits a missing stop only after a full image.
      if (pixels == width * height) {
        if (at < data.Length && data[at] == 0)
          ++at;
        return at;
      }
    }
  }

  private readonly record struct Block(byte Type, int Start, int Payload, int End, int Duration);

  private IEnumerable<Block> _Blocks() {
    var at = 15;
    while (at < this._data.Length) {
      var start = at;
      var type = this._data.Span[at++];
      if (type == 0x14)
        yield break;
      var duration = 0;
      int payload;
      if (type == 2) {
        payload = at;
        Require(this._data.Span, at, 768);
        at += 768;
      } else if (type is 0x7c or 0x7d) {
        if (type == 0x7c) {
          Require(this._data.Span, at, 3);
          at += 3;
        }
        duration = Read16(this._data.Span, at);
        at += 2;
        payload = at;
        Require(this._data.Span, at, duration);
        at += duration;
      } else if (IsPicture(type)) {
        duration = this.Delay + Read16(this._data.Span, at);
        at += 2;
        payload = at;
        at = PictureEnd(this._data.Span, at, type, this.Width, this.Height);
      } else
        throw new InvalidDataException($"Unknown Bethesda VID block 0x{type:X2}.");
      yield return new(type, start, payload, at, duration);
    }
    throw new InvalidDataException("Bethesda VID has no end block.");
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(BethsoftVidContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var result = new List<MediaStreamInfo>(2);
    var rate = DefaultRate;
    var video = false;
    var audio = false;
    using var blocks = container._Blocks().GetEnumerator();
    while (true) {
      // Stream discovery must not hide complete earlier packets in a damaged silent clip.
      // The packet walk itself still reports the error at the damaged block.
      try {
        if (!blocks.MoveNext())
          break;
      } catch (InvalidDataException) when (result.Count > 0) {
        break;
      }
      var block = blocks.Current;
      if (block.Type == 0x7c)
        rate = Rate(container._data.Span[block.Start + 3]);
      if (block.Type is 0x7c or 0x7d && !audio) {
        audio = true;
        result.Add(new() {
          Index = result.Count, Kind = MediaStreamKind.Audio, Codec = AudioCodec, CodecId = "pcm_u8",
          SampleRate = rate, Channels = 1, BitsPerSample = 8, TimeBase = new(1, rate),
        });
      } else if (IsPicture(block.Type) && !video) {
        video = true;
        result.Add(new() {
          Index = result.Count, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "bethsoftvid",
          Width = container.Width, Height = container.Height, BitsPerPixel = 8,
          TimeBase = new(185, rate), DeclaredFrameCount = Read16(container._data.Span, 5),
          ContainerPrivateData = container._data.Slice(11, 4),
        });
      }
      if (audio && video)
        break;
    }
    return result;
  }

  public static IEnumerable<CodedPacket> ReadPackets(BethsoftVidContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var video = -1;
    var audio = -1;
    var next = 0;
    long videoTime = 0, audioTime = 0;
    ReadOnlyMemory<byte> palette = default;
    foreach (var block in container._Blocks()) {
      if (block.Type == 2) {
        palette = container._data.Slice(block.Start, 769);
        continue;
      }
      if (block.Type is 0x7c or 0x7d) {
        if (audio < 0)
          audio = next++;
        yield return new(audio, container._data.Slice(block.Payload, block.Duration), audioTime, audioTime,
          block.Duration, true, ContainerPrivateData: block.Type == 0x7c ? container._data.Slice(block.Start + 1, 3) : default);
        audioTime += block.Duration;
        continue;
      }
      if (video < 0)
        video = next++;
      var prefix = palette.Length;
      var bytes = new byte[prefix + 1 + block.End - block.Payload];
      palette.Span.CopyTo(bytes);
      bytes[prefix] = block.Type;
      container._data.Span[block.Payload..block.End].CopyTo(bytes.AsSpan(prefix + 1));
      palette = default;
      yield return new(video, bytes, videoTime, videoTime, block.Duration, block.Type == 3);
      videoTime += block.Duration;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(BethsoftVidContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  public static VideoMetadata Metadata(BethsoftVidContainer container)
    => new() { Streams = Streams(container).Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray() };
}

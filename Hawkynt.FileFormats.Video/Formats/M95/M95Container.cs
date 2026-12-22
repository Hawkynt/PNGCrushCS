using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;

namespace FileFormat.M95;

/// <summary>Sector-indexed Cyberia 2 movies. Coded pictures and palettes remain opaque.</summary>
/// <remarks>A picture packet is one flags byte, the coded picture and, when the flags say so, the
/// 768-byte RGB palette that becomes active with it.</remarks>
[FormatMimeType("video/x-m95")]
[FormatDetectionPriority(1000)]
public sealed class M95Container : IVideoContainerReader<M95Container> {

  internal const int SectorSize = 2048;
  internal const int IndexSize = 4096;
  internal const int DescriptorSize = 92;
  internal const int MaximumPictures = 14;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("M95 ");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly Block[] _blocks;

  private readonly record struct Block(int Offset, int Size, int Pictures);
  private readonly record struct Layout(int[] Pictures, int[] Boundaries, int Sound, int Palette);
  private readonly record struct Wave(ReadOnlyMemory<byte> Format, ReadOnlyMemory<byte> Payload);

  private M95Container(ReadOnlyMemory<byte> data, Block[] blocks) {
    this._data = data;
    this._blocks = blocks;
  }

  public static string PrimaryExtension => ".m95";
  public static string[] FileExtensions => [".m95"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < IndexSize || _U16(header) != 2)
      return null;

    // No magic: only claim the conservative, zero-padded index layout.
    try {
      var index = _ReadIndex(header);
      var used = index.Length * 4;
      return header.Slice(used, IndexSize - used).IndexOfAnyExcept((byte)0) < 0 ? true : null;
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static M95Container FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static M95Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data, _ReadIndex(data));
  }

  public static M95Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private static Block[] _ReadIndex(ReadOnlySpan<byte> data) {
    if (data.Length < IndexSize)
      throw new InvalidDataException("M95 requires a 4096-byte sector index.");

    var blocks = new List<Block>();
    var previousEnd = IndexSize;
    for (var at = 0; at < IndexSize; at += 4) {
      var sectors = data[at + 2];
      if (sectors == 0)
        break;

      var start = _U16(data[at..]) * SectorSize;
      var pictures = data[at + 3];
      if (start < previousEnd || pictures is < 1 or > MaximumPictures)
        throw new InvalidDataException($"Invalid M95 sector index record at byte {at}.");

      var size = sectors * SectorSize;
      blocks.Add(new(start, size, pictures));
      previousEnd = start + size;
    }

    if (blocks.Count == 0)
      throw new InvalidDataException("M95 has no indexed picture blocks.");

    return blocks.ToArray();
  }

  private ReadOnlyMemory<byte> _Available(Block block) {
    if (block.Offset > this._data.Length - DescriptorSize)
      throw new InvalidDataException($"Truncated M95 block descriptor at byte {block.Offset}.");

    return this._data.Slice(block.Offset, Math.Min(block.Size, this._data.Length - block.Offset));
  }

  private static Layout _Describe(ReadOnlyMemory<byte> block, int size, int pictures) {
    if (block.Length < DescriptorSize)
      throw new InvalidDataException("Truncated M95 block descriptor.");

    var span = block.Span;
    var starts = new int[pictures];
    var boundaries = new List<int>(pictures + 6) { size };
    for (var i = 0; i < pictures; ++i) {
      var start = _Offset(span, i * 4, size);
      if (start == 0 || start == size || (i > 0 && start <= starts[i - 1]))
        throw new InvalidDataException("Invalid or overlapping M95 picture offsets.");

      starts[i] = start;
      boundaries.Add(start);
    }

    var sound = _Offset(span, 64, size);
    var palette = _Offset(span, 80, size);
    foreach (var offset in new[] { 56, 64, 80, 84, 88 }) {
      var start = _Offset(span, offset, size);
      if (start == 0)
        continue;
      if ((offset is 64 or 80) && (start == size || starts.Contains(start)))
        throw new InvalidDataException("M95 sound or palette overlaps a picture or the end of its block.");

      boundaries.Add(start);
    }

    if (sound != 0 && sound == palette)
      throw new InvalidDataException("M95 sound and palette overlap.");

    return new(starts, boundaries.Distinct().OrderBy(x => x).ToArray(), sound, palette);
  }

  private static int _Offset(ReadOnlySpan<byte> span, int at, int size) {
    var value = _U32(span[at..]);
    if (value != 0 && (value < DescriptorSize || value > (uint)size))
      throw new InvalidDataException($"M95 block-relative offset at descriptor byte {at} is outside the block.");

    return (int)value;
  }

  private static int _End(Layout layout, int start) {
    foreach (var end in layout.Boundaries)
      if (end > start)
        return end;
    throw new InvalidDataException("M95 region has no end.");
  }

  private static ReadOnlyMemory<byte> _Region(ReadOnlyMemory<byte> block, int start, int end) {
    if (end > block.Length)
      throw new InvalidDataException($"Truncated M95 region at block byte {start}.");
    return block[start..end];
  }

  private static Wave _ReadWave(ReadOnlyMemory<byte> block, Layout layout) {
    var start = layout.Sound;
    var end = _End(layout, start);
    if (end - start < 12 || block.Length - start < 12)
      throw new InvalidDataException("Truncated M95 WAVE header.");

    var header = block.Span.Slice(start, 12);
    if (!header[..4].SequenceEqual("RIFF"u8) || !header[8..].SequenceEqual("WAVE"u8))
      throw new InvalidDataException("M95 sound region is not RIFF/WAVE.");

    var length = (long)_U32(header[4..]) + 8;
    if (length < 12 || length > end - start || length > block.Length - start)
      throw new InvalidDataException("Truncated or oversized M95 RIFF/WAVE object.");

    var wave = block.Slice(start, (int)length);
    ReadOnlyMemory<byte> format = default, payload = default;
    var hasData = false;
    foreach (var chunk in RiffScanner.Walk(wave, 12, wave.Length)) {
      if (chunk.IsTruncated)
        throw new InvalidDataException("Truncated M95 WAVE chunk.");
      switch (chunk.Id.ToString()) {
        case "fmt ":
          if (!format.IsEmpty)
            throw new InvalidDataException("M95 WAVE has multiple format chunks.");
          format = chunk.Body;
          break;
        case "data":
          if (hasData)
            throw new NotSupportedException("M95 WAVE with multiple data chunks is unsupported.");
          payload = chunk.Body;
          hasData = true;
          break;
      }
    }

    if (format.Length < 16 || !hasData)
      throw new InvalidDataException("M95 WAVE is missing its format or data chunk.");

    var fmt = format.Span;
    var rate = _U32(fmt[4..]);
    var alignment = _U16(fmt[12..]);
    if (rate == 0 || rate > int.MaxValue || _U16(fmt[2..]) == 0 || alignment == 0)
      throw new InvalidDataException("M95 WAVE has invalid sample geometry.");
    if (_U16(fmt) == 1 && payload.Length % alignment != 0)
      throw new InvalidDataException("M95 PCM data ends inside a sample frame.");

    return new(format, payload);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(M95Container container) {
    ArgumentNullException.ThrowIfNull(container);
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "m95",
      Width = 320, Height = 192, BitsPerPixel = 8,
      DeclaredFrameCount = container._blocks.Sum(b => b.Pictures),
    };

    foreach (var entry in container._blocks) {
      var block = container._Available(entry);
      var layout = _Describe(block, entry.Size, entry.Pictures);
      if (layout.Sound == 0)
        continue;
      var wave = _ReadWave(block, layout);
      var fmt = wave.Format.Span;
      var rate = (int)_U32(fmt[4..]);
      return [video, new() {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = new(_U16(fmt)),
        SampleRate = rate, Channels = _U16(fmt[2..]), BitsPerSample = _U16(fmt[14..]),
        TimeBase = new(1, rate), CodecPrivateData = wave.Format,
      }];
    }

    return [video];
  }

  public static VideoMetadata Metadata(M95Container container)
    => new() { Streams = Streams(container).Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray() };

  /// <summary>Flag bit of a picture packet's first byte: a 768-byte RGB palette follows the picture.</summary>
  internal const byte PaletteFlag = 1;

  /// <summary>The 256 RGB triplets that become active on this packet, if any.</summary>
  public static ReadOnlyMemory<byte> PaletteForPacket(CodedPacket packet) {
    if (packet.StreamIndex != 0)
      return default;
    var data = packet.Data;
    if (data.IsEmpty || (data.Span[0] & PaletteFlag) == 0 || data.Length < 1 + 768)
      return default;

    return data[^768..];
  }

  /// <summary>Joins a picture and its optional palette change into one self-contained packet.</summary>
  /// <remarks>Carrying the palette inside the payload, as C93 does, keeps the change with its picture
  /// through any container that copies packets, without packet side data in the shared model.</remarks>
  internal static byte[] PicturePayload(ReadOnlySpan<byte> picture, ReadOnlySpan<byte> palette) {
    var payload = new byte[1 + picture.Length + palette.Length];
    payload[0] = palette.IsEmpty ? (byte)0 : PaletteFlag;
    picture.CopyTo(payload.AsSpan(1));
    palette.CopyTo(payload.AsSpan(1 + picture.Length));
    return payload;
  }

  public static IEnumerable<CodedPacket> ReadPackets(M95Container container) {
    ArgumentNullException.ThrowIfNull(container);
    long frame = 0, sample = 0;
    ReadOnlyMemory<byte> format = default;
    foreach (var entry in container._blocks) {
      var block = container._Available(entry);
      foreach (var packet in ReadBlockPackets(block, entry.Size, entry.Pictures, frame, sample)) {
        if (packet.StreamIndex == 1) {
          if (!format.IsEmpty && !format.Span.SequenceEqual(packet.ContainerPrivateData.Span))
            throw new NotSupportedException("M95 WAVE format changes between blocks are unsupported.");
          format = packet.ContainerPrivateData;
          sample += packet.Duration ?? 0;
        }

        yield return packet;
      }

      frame += entry.Pictures;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(M95Container container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  internal static IEnumerable<CodedPacket> ReadBlockPackets(
    ReadOnlyMemory<byte> block, int size, int pictures, long frame, long sample) {
    var layout = _Describe(block, size, pictures);
    var paletteAt = layout.Palette;
    var paletteFrame = paletteAt != 0 && paletteAt < block.Length ? block.Span[paletteAt] : -1;
    if (paletteFrame >= pictures)
      throw new InvalidDataException("M95 palette names a picture outside its block.");

    for (var i = 0; i < pictures; ++i) {
      var start = layout.Pictures[i];
      var bytes = _Region(block, start, _End(layout, start));
      ReadOnlyMemory<byte> palette = default;
      if (i == paletteFrame) {
        if (_End(layout, paletteAt) - paletteAt < 769)
          throw new InvalidDataException("M95 palette overlaps the next region.");
        palette = _Region(block, paletteAt + 1, paletteAt + 769);
      }

      // Preserve the block template once, without copying its undocumented regions.
      var privateData = i == 0 && block.Length == size ? block : default;
      yield return new CodedPacket(0, PicturePayload(bytes.Span, palette.Span), frame + i, frame + i, ContainerPrivateData: privateData);
    }

    if (paletteAt != 0 && paletteFrame < 0)
      throw new InvalidDataException("Truncated M95 palette.");

    if (layout.Sound != 0) {
      var wave = _ReadWave(block, layout);
      var pcm = _U16(wave.Format.Span) == 1;
      long? duration = pcm ? wave.Payload.Length / _U16(wave.Format.Span[12..]) : null;
      yield return new(1, wave.Payload, pcm ? sample : null, pcm ? sample : null, duration,
        IsKeyFrame: pcm, ContainerPrivateData: wave.Format);
    }

    if (block.Length != size)
      throw new InvalidDataException("Truncated M95 sector block.");
  }

  private static ushort _U16(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16LittleEndian(data);
  private static uint _U32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32LittleEndian(data);
}

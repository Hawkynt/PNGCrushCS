using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.NoctropolisVid;

/// <summary>Flashpoint's paletted VID movie (versions 1 and 2) with optional unsigned mono PCM.</summary>
[FormatMimeType("video/x-noctropolis-vid")]
public sealed class NoctropolisVidContainer : IVideoContainerReader<NoctropolisVidContainer> {
  internal const int HeaderSize = 15;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("VID ");
  internal static readonly CodecTag AudioCodec = new(1);

  internal readonly record struct Chunk(byte Type, int Start, int End, int AudioOffset = 0, int AudioRate = 0);

  public required ReadOnlyMemory<byte> Data { get; init; }
  public required int Width { get; init; }
  public required int Height { get; init; }
  public required int FrameCount { get; init; }
  public required int FrameDelay { get; init; }
  public required int AudioRate { get; init; }
  public required int Version { get; init; }

  public static string PrimaryExtension => ".vid";
  public static string[] FileExtensions => [".vid"];

  // Like ScummVM's Access player, refuse a zero frame delay: the reader cannot time such a movie,
  // and Bethesda VID, which shares the tag and version, permits it.
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 13 || !header.StartsWith("VID\0"u8) || header[4] is not (1 or 2))
      return null;
    return BinaryPrimitives.ReadUInt16LittleEndian(header[11..]) != 0;
  }

  public static NoctropolisVidContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static NoctropolisVidContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static NoctropolisVidContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return _Open(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(NoctropolisVidContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = VideoCodec,
      CodecId = "Noctropolis VID",
      Width = container.Width,
      Height = container.Height,
      BitsPerPixel = 8,
      TimeBase = new Rational(1, 60),
      FrameRate = new Rational(60, container.FrameDelay),
      DeclaredFrameCount = container.FrameCount,
      ContainerPrivateData = container.Data[..HeaderSize],
    };
    return container.AudioRate == 0 ? [video] : [video, new() {
      Index = 1,
      Kind = MediaStreamKind.Audio,
      Codec = AudioCodec,
      CodecId = "pcm_u8",
      SampleRate = container.AudioRate,
      Channels = 1,
      BitsPerSample = 8,
      TimeBase = new Rational(1, container.AudioRate),
    }];
  }

  public static VideoMetadata Metadata(NoctropolisVidContainer container) {
    var streams = Streams(container);
    var metadata = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      metadata[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() { Streams = metadata };
  }

  public static IEnumerable<CodedPacket> ReadPackets(NoctropolisVidContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    long videoTime = 0, audioTime = 0;
    foreach (var chunk in _Walk(container.Data, container.Width, container.Height, container.Version)) {
      var data = container.Data;
      if (chunk.Type is 0x7C or 0x7D) {
        var length = chunk.End - chunk.AudioOffset;
        yield return new(1, data.Slice(chunk.AudioOffset, length), audioTime, audioTime, length, true,
          ContainerPrivateData: data.Slice(chunk.Start, chunk.AudioOffset - chunk.Start));
        audioTime += length;
      } else if (chunk.Type == 2) {
        yield return new(0, data.Slice(chunk.Start, chunk.End - chunk.Start));
      } else {
        yield return new(0, data.Slice(chunk.Start, chunk.End - chunk.Start), videoTime, videoTime, container.FrameDelay);
        videoTime += container.FrameDelay;
      }
    }
  }

  private static NoctropolisVidContainer _Open(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException("A Noctropolis VID header requires 15 bytes.");
    if (!data.Span.StartsWith("VID\0"u8) || data.Span[4] is not (1 or 2))
      throw new NotSupportedException("Expected Noctropolis VID version 1 or 2.");
    var version = data.Span[4];
    var frames = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[5..]);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[7..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[9..]);
    var delay = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[11..]);
    if (width == 0 || height == 0 || delay == 0)
      throw new InvalidDataException("Noctropolis VID dimensions and frame delay must be positive.");

    var count = 0;
    var rate = 0;
    var continuations = false;
    foreach (var chunk in _Walk(data, width, height, version)) {
      if (chunk.Type is 0 or 1 or 3 or 4)
        ++count;
      if (chunk.Type == 0x7C) {
        if (rate != 0 && rate != chunk.AudioRate)
          throw new NotSupportedException("Noctropolis VID audio rate changes are not supported.");
        rate = chunk.AudioRate;
      } else if (chunk.Type == 0x7D)
        continuations = true;
    }

    // Continuations may come first (BOOTH3.VID opens with two), but some 7C must give their rate.
    if (continuations && rate == 0)
      throw new InvalidDataException("Noctropolis VID has audio continuations but no audio header.");
    if (count != frames)
      throw new InvalidDataException($"Noctropolis VID declares {frames} frames but contains {count}.");

    return new() { Data = data, Width = width, Height = height, FrameCount = frames, FrameDelay = delay, AudioRate = rate, Version = version };
  }

  private static IEnumerable<Chunk> _Walk(ReadOnlyMemory<byte> data, int width, int height, int version) {
    var at = HeaderSize;
    while (at < data.Length) {
      var chunk = ReadChunk(data.Span, at, width, height, version);
      if (chunk.Type == 0x14)
        yield break;
      yield return chunk;
      at = chunk.End;
    }
  }

  internal static Chunk ReadChunk(ReadOnlySpan<byte> data, int start, int width, int height, int version) {
    var at = start + 1;
    var type = data[start];
    switch (type) {
      case 0:
        _Advance(data, ref at, 2L + (long)width * height);
        break;
      case 1:
      case 3:
      case 4:
        _Advance(data, ref at, 2);
        var rows = height;
        if (type == 4) {
          var row = _Word(data, ref at);
          if (row > height)
            throw new InvalidDataException("Noctropolis VID partial frame starts outside its raster.");

          // An original movie (C23903.VID) starts a partial frame at the last row plus one: an empty
          // picture that has no runs and no terminator.
          if (row == height)
            break;
          rows -= row;
        }
        WalkRaster(data, ref at, (long)width * rows, type == 3, version);
        break;
      case 2:
        _Advance(data, ref at, 768);
        break;
      case 0x7C:
      case 0x7D:
        var rate = 0;
        if (type == 0x7C) {
          _Advance(data, ref at, 2);
          rate = 1000000 / (256 - _Byte(data, ref at));
        }
        var size = _Word(data, ref at);
        var payload = at;
        _Advance(data, ref at, size);
        return new(type, start, at, payload, rate);
      case 0x14:
        // Some original movies repeat the end marker; anything else after it is refused.
        foreach (var trailing in data[at..])
          if (trailing != 0x14)
            throw new InvalidDataException("Unexpected bytes after Noctropolis VID end marker.");
        break;
      default:
        throw new NotSupportedException($"Unknown Noctropolis VID chunk 0x{type:X2} at {start}.");
    }
    return new(type, start, at);
  }

  /// <summary>
  /// Walks one raster. A delta (not <paramref name="fill"/>) ends at a zero command or at the raster's
  /// end; there version 2 has one more zero byte and version 1 none. A delta's 80 skips nothing.
  /// Version 1 cuts a delta's last run at the raster's end, taking only the literal bytes it uses.
  /// </summary>
  internal static void WalkRaster(ReadOnlySpan<byte> data, ref int at, long pixels, bool fill, int version, Span<byte> canvas = default) {
    var destination = 0;
    while (pixels != 0) {
      var command = _Byte(data, ref at);
      if (command == 0 && !fill)
        return;
      var count = command & 127;
      var repeated = (command & 128) != 0;
      if (count == 0 && !(repeated && !fill))
        throw new InvalidDataException("Invalid Noctropolis VID raster run length.");
      if (count > pixels) {
        if (fill || version != 1)
          throw new InvalidDataException("Invalid Noctropolis VID raster run length.");
        count = (int)pixels;
      }
      var payload = at;
      _Advance(data, ref at, repeated ? (fill ? 1 : 0) : count);
      if (!canvas.IsEmpty) {
        if (!repeated)
          data.Slice(payload, count).CopyTo(canvas[destination..]);
        else if (fill)
          canvas.Slice(destination, count).Fill(data[payload]);
        destination += count;
      }
      pixels -= count;
    }
    if (!fill && version != 1 && _Byte(data, ref at) != 0)
      throw new InvalidDataException("Noctropolis VID delta raster is missing its zero terminator.");
  }

  private static byte _Byte(ReadOnlySpan<byte> data, ref int at) {
    _Advance(data, ref at, 1);
    return data[at - 1];
  }

  private static ushort _Word(ReadOnlySpan<byte> data, ref int at) {
    _Advance(data, ref at, 2);
    return BinaryPrimitives.ReadUInt16LittleEndian(data[(at - 2)..]);
  }

  private static void _Advance(ReadOnlySpan<byte> data, ref int at, long count) {
    if (count > data.Length - at)
      throw new InvalidDataException($"Truncated Noctropolis VID chunk at byte {at}.");
    at += (int)count;
  }
}

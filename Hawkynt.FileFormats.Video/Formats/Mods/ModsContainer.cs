using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mods;

/// <summary>Nintendo DS MODSN2/MODSN3 packet container, including opaque inline audio.</summary>
[FormatMimeType("video/x-mods")]
public sealed class ModsContainer : IVideoContainerReader<ModsContainer> {

  internal const int HeaderSize = 48;
  internal const int FpsScale = 1 << 24;
  internal static readonly CodecTag Codec = CodecTag.FromCharacters("MOBI");
  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _indexAt;
  private readonly int _indexCount;
  private readonly int _packetEnd;
  private readonly int _firstOffset;
  private readonly uint _frameCount;
  private readonly uint _fps;
  private readonly int _width;
  private readonly int _height;

  private ModsContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    var span = data.Span;
    if (span.Length < HeaderSize || MatchesSignature(span) != true)
      throw new InvalidDataException("Invalid or truncated MODS N2/N3 header.");

    this._frameCount = Read32(span, 8);
    var width = Read32(span, 12);
    var height = Read32(span, 16);
    this._fps = Read32(span, 20);
    if (width > int.MaxValue || height > int.MaxValue || this._fps == 0)
      throw new InvalidDataException("Invalid MODS dimensions or frame rate.");
    this._width = (int)width;
    this._height = (int)height;

    var indexAt = Read32(span, 40);
    var count = Read32(span, 44);
    if (indexAt < HeaderSize || count == 0 || count > this._frameCount)
      throw new InvalidDataException("Invalid MODS keyframe table.");

    var audioAt = Read32(span, 36);
    if (audioAt != 0 && (audioAt < HeaderSize || audioAt >= indexAt))
      throw new InvalidDataException("Invalid MODS audio codebook offset.");

    if (indexAt > span.Length) {
      // Only the two observed canonical header layouts provide a first packet
      // offset without the index. Do not scan for a plausible descriptor.
      var first = span[5] == (byte)'2' ? HeaderSize
        : span.Length >= HeaderSize + 4 && span.Slice(HeaderSize, 4).SequenceEqual("HE\0\0"u8)
          ? HeaderSize + 4 : -1;
      if (first < 0 || first > span.Length - 4 || (audioAt != 0 && audioAt < first))
        throw new InvalidDataException("Missing MODS keyframe table and no canonical first record.");

      this._firstOffset = first;
      this._indexAt = span.Length;
      this._packetEnd = audioAt != 0 && audioAt < span.Length ? (int)audioAt : span.Length;
      this._indexCount = 0;
      return;
    }

    if (count * 8L > span.Length - (long)indexAt)
      throw new InvalidDataException("Truncated MODS keyframe table.");

    this._indexAt = (int)indexAt;
    this._indexCount = (int)count;
    this._packetEnd = audioAt == 0 ? this._indexAt : (int)audioAt;

    var previousFrame = 0u;
    var previousOffset = 0u;
    for (var i = 0; i < this._indexCount; ++i) {
      var (frame, offset) = this._Entry(i);
      if (frame >= this._frameCount || offset < HeaderSize || offset > this._packetEnd - 4
          || (i == 0 ? frame != 0 : frame <= previousFrame || offset <= previousOffset))
        throw new InvalidDataException("Invalid MODS keyframe index coordinates.");
      previousFrame = frame;
      previousOffset = offset;
    }

    this._firstOffset = (int)this._Entry(0).Offset;
  }

  /// <summary>Audio codec number as stored in the MODS header.</summary>
  public ushort AudioCodec => BinaryPrimitives.ReadUInt16LittleEndian(this._data.Span[24..]);
  /// <summary>Number of inline audio channels.</summary>
  public ushort AudioChannels => BinaryPrimitives.ReadUInt16LittleEndian(this._data.Span[26..]);
  /// <summary>Inline audio sampling rate.</summary>
  public uint AudioSampleRate => Read32(this._data.Span, 28);

  public static string PrimaryExtension => ".mods";
  public static string[] FileExtensions => [".mods"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 20 && (header[..8].SequenceEqual("MODSN3\x0A\0"u8) || header[..8].SequenceEqual("MODSN2\x0A\0"u8))
       && Read32(header, 8) != 0 && Read32(header, 12) != 0 && Read32(header, 16) != 0;

  public static ModsContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static ModsContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static ModsContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(ModsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var prefixLength = container._firstOffset - HeaderSize;
    var suffixLength = container._indexAt - container._packetEnd;
    var privateData = new byte[checked(13 + prefixLength + suffixLength)];
    container._data.Span.Slice(24, 8).CopyTo(privateData);
    BinaryPrimitives.WriteUInt32LittleEndian(privateData.AsSpan(8), (uint)prefixLength);
    privateData[12] = container._data.Span[5];
    container._data.Span.Slice(HeaderSize, prefixLength).CopyTo(privateData.AsSpan(13));
    container._data.Span.Slice(container._packetEnd, suffixLength).CopyTo(privateData.AsSpan(13 + prefixLength));

    MediaStreamInfo video = new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = Codec,
      CodecId = "mobiclip",
      Width = container._width, Height = container._height,
      FrameRate = new Rational(container._fps, FpsScale),
      TimeBase = new Rational(FpsScale, container._fps),
      DeclaredFrameCount = container._frameCount,
      ContainerPrivateData = privateData,
    };
    return container._AudioStream() is { } audio ? [video, audio] : [video];
  }

  public static VideoMetadata Metadata(ModsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._AudioStream() is { } audio
      ? new() { Streams = [new(0, MediaStreamKind.Video, Codec), new(1, MediaStreamKind.Audio, audio.Codec)] }
      : new() { Streams = [new(0, MediaStreamKind.Video, Codec)] };
  }

  /// <summary>
  /// The inline audio as stream 1: a view of bytes stored inside the stream-0 records, or null when
  /// the file has none this reader can locate.
  /// </summary>
  /// <remarks>
  /// SX needs its codebooks (codebook offset and one 3124-byte block per channel); FastAudio, IMA
  /// ADPCM and PCM are embedded per record. A header channel count of zero means stereo, as in
  /// mobipeg's demuxer. Codec numbers outside 1..4 stay opaque inside the records.
  /// </remarks>
  private MediaStreamInfo? _AudioStream() {
    var codec = this.AudioCodec;
    var channels = this.AudioChannels == 0 && codec != 1 ? 2 : (int)this.AudioChannels;
    var rate = this.AudioSampleRate;
    if (rate is 0 or > 384_000)
      return null;
    switch (codec) {
      case 1: {
        var audioAt = Read32(this._data.Span, 36);
        if (channels is < 1 or > 2 || audioAt == 0 || audioAt > this._indexAt
            || (long)channels * Codecs.SxAudioDecoder.CodebookBytes > this._indexAt - audioAt)
          return null;
        return new() {
          Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("VXAU"), CodecId = "vx_audio",
          Channels = channels, SampleRate = (int)rate, TimeBase = new(1, (int)rate),
          CodecPrivateData = this._data.Slice((int)audioAt, channels * Codecs.SxAudioDecoder.CodebookBytes).ToArray(),
        };
      }
      case 2 when channels is >= 1 and <= 2 || (channels <= 32 && (channels & 1) == 0):
        return new() {
          Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("FAST"), CodecId = "fastaudio",
          Channels = channels, SampleRate = (int)rate, TimeBase = new(1, (int)rate),
        };
      case 3 when channels is >= 1 and <= 2:
        return new() {
          Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("INDS"), CodecId = "adpcm_ima_nds",
          Channels = channels, SampleRate = (int)rate, TimeBase = new(1, (int)rate),
        };
      case 4 when channels is >= 1 and <= 2:
        return new() {
          Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("s16l"), CodecId = "pcm_s16le",
          Channels = channels, SampleRate = (int)rate, BitsPerSample = 16, TimeBase = new(1, (int)rate),
        };
      default:
        return null;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(ModsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk(0);
  }

  /// <summary>Stream 0 yields the stored records; stream 1 yields the audio split out of them.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(ModsContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return streamIndex switch {
      0 => ReadPackets(container),
      1 when container._AudioStream() is { } audio => container._AudioPackets(audio),
      _ => [],
    };
  }

  /// <summary>
  /// Splits each record's inline audio from its video bits, packet for packet as mobipeg's MODS
  /// demuxer (libavformat/mods.c, LGPL-2.1-or-later) hands them to its audio decoders.
  /// </summary>
  /// <remarks>
  /// The video bits have no length field: the record is decoded with <see cref="Codecs.MobiclipVideoDecoder"/>
  /// and the audio starts at the next 16-bit word after the last bit it read. N3 key frames put a
  /// four-byte word between video and audio. FastAudio becomes one packet per 256-sample block, IMA
  /// ADPCM one packet per record (key-frame packets keep the word and the per-channel re-prime
  /// headers), PCM one interleaved packet per record, and SX one packet per record prefixed with its
  /// u32 frame count. Files written by mobipeg's muxer end each record with a
  /// <c>[pad][0][u16 audio size]</c> suffix, which is honoured where it agrees with the record.
  /// </remarks>
  private IEnumerable<CodedPacket> _AudioPackets(MediaStreamInfo audio) {
    var codec = this.AudioCodec;
    var channels = audio.Channels;
    var keyWord = this._data.Span[5] == (byte)'2' ? 0 : 4;
    var video = codec is 1 or 2 or 3 ? Codecs.MobiclipVideoDecoder.Create(Streams(this)[0]) : null;
    var pts = 0L;
    foreach (var record in this._Walk(0)) {
      var data = record.Data;
      var size = data.Length;
      var blocks = BinaryPrimitives.ReadUInt16LittleEndian(record.ContainerPrivateData.Span);
      var isKey = size >= 2 && (data.Span[1] & 0x80) != 0;
      var videoEnd = -1;
      if (video != null) {
        video.TryDecode(record, out _);
        videoEnd = video.ConsumedBytes;
        if (videoEnd > size)
          throw new InvalidDataException($"MODS frame {record.PresentationTimestamp}: the video bits run past the record, so its audio cannot be located.");
      }

      var span = data.Span;
      var storedSize = size >= 4 ? BinaryPrimitives.ReadUInt16LittleEndian(span[(size - 2)..]) : 0;
      var storedPad = size >= 4 ? span[size - 4] : 0;
      switch (codec) {
        case 2: {
          if (blocks == 0)
            break;
          var start = videoEnd + (isKey ? keyWord : 0);
          var length = blocks * channels * Codecs.FastAudioDecoder.BlockBytes;
          if (start + length > size)
            throw new InvalidDataException($"MODS frame {record.PresentationTimestamp}: {blocks} FastAudio blocks do not fit after the video bits.");
          for (var b = 0; b < blocks; ++b, pts += Codecs.FastAudioDecoder.SamplesPerBlock)
            yield return new(1, data.Slice(start + b * channels * Codecs.FastAudioDecoder.BlockBytes, channels * Codecs.FastAudioDecoder.BlockBytes),
              pts, pts, Codecs.FastAudioDecoder.SamplesPerBlock, true);
          break;
        }
        case 3: {
          if (blocks == 0)
            break;
          var length = blocks * channels * Codecs.ModsImaAdpcmDecoder.BlockBytes + (isKey ? keyWord + 4 * channels : 0);
          if (length > size)
            throw new InvalidDataException($"MODS frame {record.PresentationTimestamp}: {blocks} IMA ADPCM blocks do not fit in the record.");
          int start;
          if (storedPad <= 3 && size >= 4 && span[size - 3] == 0 && storedSize == length && size - 4 - storedPad - storedSize >= 0)
            start = size - 4 - storedPad - storedSize;
          else {
            start = Math.Min(videoEnd, size - length);
            // The decoder's position can land one word late when the video ends on a word boundary; a
            // key frame's re-prime headers (step index 0..88 per channel) prove when to step back.
            if (isKey && start >= 2)
              for (var c = 0; c < channels; ++c) {
                var at = start + keyWord + c * (Codecs.ModsImaAdpcmDecoder.BlockBytes + 4);
                if (at + 2 > size || BinaryPrimitives.ReadUInt16LittleEndian(span[at..]) > 88) {
                  start -= 2;
                  break;
                }
              }
          }

          var fill = isKey ? 4 - keyWord : 0;
          var packet = new byte[fill + length];
          span.Slice(start, length).CopyTo(packet.AsSpan(fill));
          var header = packet.Length % (channels * Codecs.ModsImaAdpcmDecoder.BlockBytes) == 0 ? 0 : 4 + 4 * channels;
          var duration = (packet.Length - header) / (channels * Codecs.ModsImaAdpcmDecoder.BlockBytes) * Codecs.ModsImaAdpcmDecoder.SamplesPerBlock;
          yield return new(1, packet, pts, pts, duration, true);
          pts += duration;
          break;
        }
        case 4: {
          int start, length;
          if (storedSize > 0 && storedSize <= size && storedPad <= 3 && size >= 4) {
            length = storedSize;
            start = size - 4 - storedPad - storedSize;
          } else {
            length = blocks * channels * 512;
            start = size - length;
          }

          if (length == 0)
            break;
          if (start < 0 || start + length > size)
            throw new InvalidDataException($"MODS frame {record.PresentationTimestamp}: the PCM audio does not fit in the record.");
          // Stored channel after channel; handed out interleaved.
          var perChannel = length / (channels * 2);
          var packet = new byte[perChannel * channels * 2];
          for (var i = 0; i < perChannel; ++i)
            for (var c = 0; c < channels; ++c)
              span.Slice(start + (c * perChannel + i) * 2, 2).CopyTo(packet.AsSpan((i * channels + c) * 2));
          yield return new(1, packet, pts, pts, perChannel, true);
          pts += perChannel;
          break;
        }
        case 1: {
          var frames = blocks * channels;
          if (frames == 0 || size < 4)
            break;
          int start, length;
          if (storedSize > 0 && storedPad <= 3 && storedSize + storedPad + 4 <= size) {
            start = size - 4 - storedPad - storedSize;
            length = storedSize;
            if (isKey && length >= 4) {
              start += 4;
              length -= 4;
            }
          } else {
            start = videoEnd;
            if (isKey && start + keyWord <= size)
              start += keyWord;
            length = size - start;
          }

          if (length <= 0)
            break;
          var packet = new byte[4 + length];
          BinaryPrimitives.WriteUInt32LittleEndian(packet, (uint)frames);
          span.Slice(start, length).CopyTo(packet.AsSpan(4));
          var duration = blocks * Codecs.SxAudioDecoder.SamplesPerFrame;
          yield return new(1, packet, pts, pts, duration, true);
          pts += duration;
          break;
        }
      }
    }
  }

  /// <summary>Walks from the indexed keyframe at or before the requested frame.</summary>
  public IEnumerable<CodedPacket> ReadFromKeyFrame(uint frame) {
    if (this._indexCount == 0)
      throw new InvalidDataException("Cannot seek in MODS without its keyframe table.");
    if (frame >= this._frameCount)
      throw new ArgumentOutOfRangeException(nameof(frame));

    var low = 0;
    var high = this._indexCount - 1;
    while (low < high) {
      var mid = low + (high - low + 1) / 2;
      if (this._Entry(mid).Frame <= frame)
        low = mid;
      else
        high = mid - 1;
    }

    return this._Walk(low);
  }

  private IEnumerable<CodedPacket> _Walk(int key) {
    var (frame, offset) = this._indexCount == 0 ? (0u, (uint)this._firstOffset) : this._Entry(key);
    var at = (int)offset;
    for (; frame < this._frameCount; ++frame) {
      if (at > this._packetEnd - 4)
        throw new InvalidDataException("Truncated MODS frame descriptor.");

      var isKey = this._indexCount == 0 ? frame == 0 : key < this._indexCount && this._Entry(key).Frame == frame;
      if (key < this._indexCount) {
        var next = this._Entry(key);
        if (isKey ? next.Offset != at : next.Offset <= at)
          throw new InvalidDataException("MODS keyframe index disagrees with record boundaries.");
      }

      if (isKey && this._indexCount != 0)
        ++key;

      var descriptor = Read32(this._data.Span, at);
      var size = (int)(descriptor >> 14);
      var payloadAt = at + 4;
      if (size == 0 || size > this._packetEnd - payloadAt)
        throw new InvalidDataException("Truncated or empty MODS frame payload.");
      if (key < this._indexCount && this._Entry(key).Offset < payloadAt + size)
        throw new InvalidDataException("MODS keyframe offset points inside a frame.");

      var blocks = (ushort)(descriptor & 0x3FFF);
      yield return new(0, this._data.Slice(payloadAt, size), frame, frame, 1, isKey,
        ContainerPrivateData: new byte[] { (byte)blocks, (byte)(blocks >> 8) });
      at = payloadAt + size;
    }

    if (this._indexCount == 0)
      throw new InvalidDataException("Missing MODS keyframe table after complete records.");
    if (at != this._packetEnd || key != this._indexCount)
      throw new InvalidDataException("MODS frame count or index disagrees with packet area.");
  }

  private (uint Frame, uint Offset) _Entry(int index) {
    var at = this._indexAt + index * 8;
    return (Read32(this._data.Span, at), Read32(this._data.Span, at + 4));
  }

  internal static uint Read32(ReadOnlySpan<byte> data, int at)
    => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Sga;

/// <summary>Digital Pictures SGA chunk demuxer; picture coding remains opaque.</summary>
[FormatMimeType("video/x-sga")]
[FormatDetectionPriority(999)]
public sealed class SgaContainer : IVideoContainerReader<SgaContainer> {

  private const int _SECTOR_SIZE = 2048;
  internal const int HeaderSize = 12;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("SGA ");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("SGAP");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly bool _sectorized;
  private readonly bool _indexed;

  private SgaContainer(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException("SGA media header is truncated.");
    this._indexed = _HasIndexedStart(data.Span);
    if (this._indexed) {
      this._data = data;
      return;
    }
    if (!IsAudio(data.Span[0]) && !IsVideo(data.Span[0]))
      throw new NotSupportedException($"SGA initial chunk/sector type 0x{data.Span[0]:X2} is unsupported (including indexed overlapping sectors).");

    ValidateHeader(data.Span);
    this._data = data;
    this._sectorized = _HasSectors(data.Span);
  }

  public static string PrimaryExtension => ".sga";
  public static string[] FileExtensions => [".sga"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (_HasIndexedStart(header))
      header = header[2..];
    if (header.Length < HeaderSize || !IsAudio(header[0]) && !IsVideo(header[0]) || header[1] > 1)
      return null;
    if (ChunkSize(header) <= HeaderSize)
      return null;
    if (IsAudio(header[0]))
      return SampleRate(header) > 0 && header[10] == 1 ? true : null;
    // Overlay dimensions use different fields and are not a reliable signature.
    if (header[0] is 0xD1 or 0xD4)
      return null;
    return header[10] is > 0 and <= 80 && header[11] is > 0 and <= 60
      && (header[0] == 0x81 || header[9] is >= 1 and <= 4) ? true : null;
  }

  public static SgaContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static SgaContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static SgaContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  internal static bool IsAudio(byte type) => type is 0xA1 or 0xA2 or 0xA3 or 0xAA;

  internal static bool IsVideo(byte type) => type is
    0x81 or 0xC1 or 0xC2 or 0xC4 or 0xC6 or 0xC7 or 0xC8 or 0xC9 or 0xCA
    or 0xCB or 0xCD or 0xD1 or 0xD4 or 0xE7 or 0xE8 or 0xE9;

  // Every tile picture FFmpeg decodes (C1, the LZSS variants and E7) is intra coded; only its
  // 4 x 16-entry hardware palette carries over, bank by bank, from earlier chunks. A chunk that
  // reloads all four banks therefore decodes alone. E8 is a documented keyframe type.
  internal static bool IsIndependentPicture(ReadOnlySpan<byte> header)
    => header[0] == 0xE8
       || header[0] is 0xC1 or 0xC6 or 0xC7 or 0xC8 or 0xC9 or 0xCB or 0xCD or 0xE7 && header[9] == 4;

  internal static int ChunkSize(ReadOnlySpan<byte> header)
    => BinaryPrimitives.ReadUInt16BigEndian(header[2..]) + 4;

  internal static int SampleRate(ReadOnlySpan<byte> header)
    => (int)((BinaryPrimitives.ReadUInt16BigEndian(header[8..]) * 12500000L + 393216) / 786432);

  internal static void ValidateHeader(ReadOnlySpan<byte> header) {
    if (header.Length < HeaderSize)
      throw new InvalidDataException("SGA chunk has a truncated media header.");
    if (!IsAudio(header[0]) && !IsVideo(header[0]))
      throw new NotSupportedException($"SGA chunk type 0x{header[0]:X2} is unsupported.");
    if (ChunkSize(header) <= HeaderSize)
      throw new InvalidDataException("SGA chunk has an empty media payload.");
    if (IsAudio(header[0])) {
      if (header[10] != 1)
        throw new NotSupportedException($"SGA audio channel/byte count {header[10]} is unsupported; only mono PCM is documented.");
      if (SampleRate(header) == 0)
        throw new InvalidDataException("SGA audio has a zero sample clock.");
    } else if (header[0] is not (0xD1 or 0xD4) && (header[10] == 0 || header[11] == 0)) {
      throw new InvalidDataException("SGA video has zero tile dimensions.");
    }
  }

  // Sectorless files are structurally indistinguishable until a sector header interrupts a chunk.
  // A sector-aligned file with an exact continuation marker has stronger framing evidence
  // than a linear walk which may accidentally absorb the marker into a zero-filled payload.
  private static bool _HasSectors(ReadOnlySpan<byte> data) {
    if (data.Length < _SECTOR_SIZE + 2)
      return false;
    var at = 0;
    var continuation = false;
    while (at < data.Length) {
      if (data[at] == 0) {
        ++at;
        continue;
      }

      if (data.Length - at < HeaderSize || !IsAudio(data[at]) && !IsVideo(data[at]))
        break;
      var size = ChunkSize(data[at..]);
      if (size <= HeaderSize || size > data.Length - at)
        break;
      var toBoundary = _SectorRemaining(at);
      if (size > toBoundary && data.Length - at - toBoundary >= 2) {
        var marker = BinaryPrimitives.ReadUInt16BigEndian(data[(at + toBoundary)..]);
        continuation |= marker == Math.Min(size - toBoundary, _SECTOR_SIZE - 2);
      }
      at += size;
    }

    if (at == data.Length)
      return continuation && data.Length % _SECTOR_SIZE == 0;
    if (continuation)
      return true;

    var boundary = BinaryPrimitives.ReadUInt16BigEndian(data[_SECTOR_SIZE..]);
    return boundary <= _SECTOR_SIZE - 2 || IsAudio(data[_SECTOR_SIZE]) || IsVideo(data[_SECTOR_SIZE]);
  }

  private static int _SectorRemaining(int at) => _SECTOR_SIZE - at % _SECTOR_SIZE;

  private static bool _HasIndexedStart(ReadOnlySpan<byte> data)
    => data.Length >= HeaderSize + 2 && (data[0] & 15) == 0 && data[0] != 0 && data[1] == 0
       && (IsVideo(data[2]) || IsAudio(data[2]) || data[2] is 0xF0 or 0xF1 or 0xF2)
       && data[3] <= 1;

  private IEnumerable<ReadOnlyMemory<byte>> _IndexedChunks() {
    var pending = new (byte[]? Data, int Written)[16];
    var data = this._data;
    var at = 0;
    while (at < data.Length) {
      var available = Math.Min(_SECTOR_SIZE, data.Length - at);
      if (available < 2)
        throw new InvalidDataException("Truncated indexed SGA sector header.");
      var sector = data.Slice(at, available);
      at += available;
      var marker = BinaryPrimitives.ReadUInt16BigEndian(sector.Span);
      if (marker == 0)
        continue;
      var index = marker >> 12;
      var remaining = marker & 0xFFF;
      if (index == 0)
        throw new InvalidDataException("Indexed SGA sector has a zero chunk index.");

      var (chunk, written) = pending[index];
      if (remaining == 0) {
        if (chunk != null)
          throw new InvalidDataException($"SGA chunk index {index} was reused before completion.");
        if (available < HeaderSize + 2)
          throw new InvalidDataException("Truncated indexed SGA chunk header.");
        var payload = sector[2..];
        ValidateHeader(payload.Span);
        var size = ChunkSize(payload.Span);
        if (size <= payload.Length) {
          yield return payload[..size];
          continue;
        }

        chunk = new byte[size];
        written = 0;
      } else {
        if (chunk == null)
          throw new InvalidDataException($"SGA continuation for inactive chunk index {index}.");
        if (remaining != Math.Min(chunk.Length - written, _SECTOR_SIZE - 2))
          throw new InvalidDataException($"Invalid SGA continuation count for chunk index {index}.");
      }

      var count = Math.Min(chunk.Length - written, available - 2);
      sector.Span.Slice(2, count).CopyTo(chunk.AsSpan(written));
      written += count;
      if (written == chunk.Length) {
        pending[index] = default;
        yield return chunk;
      } else {
        pending[index] = (chunk, written);
      }
    }

    if (pending.Any(p => p.Data != null))
      throw new InvalidDataException("Truncated indexed SGA chunk at end of file.");
  }

  private IEnumerable<ReadOnlyMemory<byte>> _Chunks() {
    if (this._indexed) {
      foreach (var chunk in this._IndexedChunks())
        yield return chunk;
      yield break;
    }

    var at = 0;
    var data = this._data;
    while (at < data.Length) {
      if (this._sectorized && at != 0 && at % _SECTOR_SIZE == 0) {
        if (data.Length - at < 2)
          throw new InvalidDataException("Truncated SGA sector header.");
        var marker = BinaryPrimitives.ReadUInt16BigEndian(data.Span[at..]);
        if (marker == 0) {
          at += Math.Min(_SECTOR_SIZE, data.Length - at);
          continue;
        }

        if (marker <= _SECTOR_SIZE - 2) {
          // A fresh sector can also carry a two-byte count; it is not part of the media header.
          at += 2;
          if (at == data.Length)
            throw new InvalidDataException("Truncated SGA sector data.");
        } else if (!IsVideo(data.Span[at]) && !IsAudio(data.Span[at])) {
          throw new NotSupportedException($"SGA unexpected continuation or indexed sector 0x{marker:X4}.");
        }
      }

      if (data.Span[at] == 0) {
        ++at;
        continue;
      }

      if (data.Length - at < HeaderSize || this._sectorized && _SectorRemaining(at) < HeaderSize)
        throw new InvalidDataException($"Truncated SGA chunk header at byte {at}.");

      var header = data.Span.Slice(at, HeaderSize);
      ValidateHeader(header);
      var size = ChunkSize(header);
      var available = Math.Min(data.Length - at, this._sectorized ? _SectorRemaining(at) : int.MaxValue);
      if (size <= available) {
        yield return data.Slice(at, size);
        at += size;
        continue;
      }

      if (!this._sectorized)
        throw new InvalidDataException($"Truncated SGA chunk at byte {at}.");

      // Only a split chunk is copied. The 16-bit payload length bounds the allocation.
      var chunk = new byte[size];
      var written = 0;
      while (written < size) {
        if (at >= data.Length)
          throw new InvalidDataException("Truncated SGA chunk continuation.");
        var count = Math.Min(size - written, Math.Min(_SectorRemaining(at), data.Length - at));
        data.Span.Slice(at, count).CopyTo(chunk.AsSpan(written));
        written += count;
        at += count;
        if (written == size)
          break;

        // A continuation starts at a physical sector boundary, after an optional blank sector.
        while (true) {
          if (at % _SECTOR_SIZE != 0 || data.Length - at < 2)
            throw new InvalidDataException("Truncated SGA sector continuation.");
          var marker = BinaryPrimitives.ReadUInt16BigEndian(data.Span[at..]);
          if (marker == 0) {
            if (data.Length - at < _SECTOR_SIZE)
              throw new InvalidDataException("Truncated SGA padding sector.");
            at += _SECTOR_SIZE;
            continue;
          }

          if (marker != Math.Min(size - written, _SECTOR_SIZE - 2))
            throw new InvalidDataException($"Unexpected SGA continuation length {marker} at byte {at}.");
          at += 2;
          break;
        }
      }

      yield return chunk;
    }
  }

  private readonly record struct StreamKey(bool Audio, byte Branch) {
    internal static StreamKey From(ReadOnlySpan<byte> chunk) => new(IsAudio(chunk[0]), chunk[1]);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(SgaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var first = new Dictionary<StreamKey, (int Width, int Height, int Rate)>();
    var frameRate = new Rational(15, 1);
    var foundAudio = false;
    try {
      foreach (var chunk in container._Chunks()) {
        var header = chunk.Span;
        var key = StreamKey.From(header);
        if (first.ContainsKey(key))
          continue;
        var rate = key.Audio ? SampleRate(header) : 0;
        var overlay = header[0] is 0xD1 or 0xD4;
        first.Add(key, (key.Audio || overlay ? 0 : header[10] * 8, key.Audio || overlay ? 0 : header[11] * 8, rate));
        if (key.Audio && !foundAudio) {
          frameRate = new(rate, chunk.Length - 4);
          foundAudio = true;
        }
      }
    } catch (InvalidDataException) when (first.Count > 0) {
      // Report complete preceding packets before surfacing truncation in the packet iterator.
    }

    var streams = new List<MediaStreamInfo>(first.Count);
    foreach (var (key, info) in first) {
      streams.Add(new() {
        Index = streams.Count,
        Kind = key.Audio ? MediaStreamKind.Audio : MediaStreamKind.Video,
        Codec = key.Audio ? AudioCodec : VideoCodec,
        CodecId = key.Audio ? "pcm_sga" : "sga_video",
        Width = info.Width,
        Height = info.Height,
        SampleRate = info.Rate,
        Channels = key.Audio ? 1 : 0,
        BitsPerSample = key.Audio ? 8 : 0,
        TimeBase = key.Audio ? new(1, info.Rate) : new(frameRate.Denominator, frameRate.Numerator),
        FrameRate = key.Audio ? Rational.Unknown : frameRate,
        ContainerPrivateData = new byte[] { key.Branch },
      });
    }

    return streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(SgaContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var tracks = new Dictionary<StreamKey, (int Index, long Next, int Rate)>();
    foreach (var chunk in container._Chunks()) {
      var key = StreamKey.From(chunk.Span);
      var rate = key.Audio ? SampleRate(chunk.Span) : 0;
      if (!tracks.TryGetValue(key, out var track))
        track = (tracks.Count, 0, rate);
      if (track.Rate != rate)
        throw new NotSupportedException("SGA audio sample clock changes within a stream.");
      var duration = key.Audio ? chunk.Length - HeaderSize : 1;
      yield return new(track.Index, key.Audio ? chunk[HeaderSize..] : chunk,
        PresentationTimestamp: track.Next, DecodeTimestamp: track.Next, Duration: duration,
        IsKeyFrame: key.Audio || IsIndependentPicture(chunk.Span),
        ContainerPrivateData: key.Audio ? chunk[..HeaderSize] : default);
      tracks[key] = (track.Index, track.Next + duration, rate);
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(SgaContainer container, int streamIndex)
    => ReadPackets(container).Where(packet => packet.StreamIndex == streamIndex);

  public static VideoMetadata Metadata(SgaContainer container)
    => new() { Streams = Streams(container).Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray() };
}

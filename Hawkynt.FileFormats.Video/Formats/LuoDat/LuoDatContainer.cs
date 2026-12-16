using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.LuoDat;

/// <summary>A Luo CCTV recorder dump containing interleaved H.264 camera packets.</summary>
/// <remarks>
/// Record framing converted from FFmpeg's LGPL-2.1-or-later luodatdec.c (Paul B Mahol, 2020).
/// The pinned Tracewind 16-camera sample confirms 128-byte headers and Annex B H.264 payloads.
/// Camera clocks are independent; only PTS and key flags are recorded by this reader.
/// Unknown audio, metadata and index layouts are not inferred. No writer is defined.
/// </remarks>
[FormatDetectionPriority(60)]
[FormatMimeType("video/x-luodat")]
public sealed class LuoDatContainer : IVideoContainerReader<LuoDatContainer> {

  private const int _DATA_START = 0x2000;
  private const int _HEADER_SIZE = 128;
  internal const int ProbeSize = _DATA_START + _HEADER_SIZE;

  private readonly Dictionary<uint, int> _cameraIndices = new();
  private readonly List<MediaStreamInfo> _streams = [];

  private LuoDatContainer(ReadOnlyMemory<byte> data) {
    this.Data = data;
    foreach (var record in _Records(data)) {
      if (this._cameraIndices.ContainsKey(record.CameraId))
        continue;

      var index = this._streams.Count;
      this._cameraIndices.Add(record.CameraId, index);
      this._streams.Add(new() {
        Index = index,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters("avc1"),
        Width = record.Width,
        Height = record.Height,
        TimeBase = new Rational(1, record.Fps),
        FrameRate = new Rational(record.Fps, 1),
      });
    }
  }

  /// <summary>The recording bytes, retained as the backing store for packet windows.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".dat";
  public static string[] FileExtensions => [".dat"];

  /// <summary>Requires the complete recorder signature, including the first record header.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= ProbeSize
       && header[..4].SequenceEqual("luo "u8)
       && header.Slice(0x1ffc, 8).SequenceEqual(" oulliu "u8)
       && BinaryPrimitives.ReadUInt32LittleEndian(header[0x2004..]) != 0
       && header.Slice(0x207c, 4).SequenceEqual(" uil"u8);

  public static LuoDatContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  /// <summary>Retains the caller\u0027s recording array without copying it.</summary>
  public static LuoDatContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (MatchesSignature(data) != true)
      throw new InvalidDataException("Not a Luo CCTV DAT recording: missing recorder signature.");

    return new(data);
  }

  public static LuoDatContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Lists H.264 cameras in first-record order, with their own dimensions and time bases.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(LuoDatContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams.AsReadOnly();
  }

  /// <summary>Walks complete packets in storage order, recovering at validated record boundaries.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(LuoDatContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    foreach (var record in _Records(container.Data))
      yield return new(
        StreamIndex: container._cameraIndices[record.CameraId],
        Data: container.Data.Slice(record.PayloadOffset, record.Size),
        PresentationTimestamp: record.Pts,
        IsKeyFrame: record.IsKey);
  }

  public static IEnumerable<CodedPacket> ReadPackets(LuoDatContainer container, int streamIndex) {
    foreach (var packet in ReadPackets(container))
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  /// <summary>Reports only the stream declarations; no recorder metadata layout is known.</summary>
  public static VideoMetadata Metadata(LuoDatContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = new List<MediaStreamMetadata>();
    foreach (var stream in container._streams)
      streams.Add(new(stream.Index, stream.Kind, stream.Codec));
    return new() { Streams = streams };
  }

  private readonly record struct _Record(uint CameraId, int Width, int Height, int Fps, long Pts, bool IsKey, int PayloadOffset, int Size);

  private static IEnumerable<_Record> _Records(ReadOnlyMemory<byte> data) {
    var pos = _DATA_START;
    var recovering = false;
    while (pos <= data.Length - _HEADER_SIZE) {
      var header = data.Span.Slice(pos, _HEADER_SIZE);
      if (header[..4].SequenceEqual("liu "u8)) {
        var size = BinaryPrimitives.ReadUInt32LittleEndian(header[60..]);
        if (size == 0 && !recovering)
          yield break;

        var width = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        var height = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
        var fps = BinaryPrimitives.ReadInt32LittleEndian(header[16..]);
        var payloadOffset = pos + _HEADER_SIZE;
        if (size > 0 && size <= data.Length - payloadOffset && width > 0 && height > 0 && fps > 0
            && (!recovering || header[124..].SequenceEqual(" uil"u8))) {
          var record = new _Record(
            BinaryPrimitives.ReadUInt32LittleEndian(header[4..]),
            width, height, fps,
            BinaryPrimitives.ReadInt64LittleEndian(header[52..]),
            BinaryPrimitives.ReadUInt32LittleEndian(header[36..]) == 1,
            payloadOffset, (int)size);
          pos = payloadOffset + record.Size;
          recovering = false;
          yield return record;
          continue;
        }
      }

      // Scan only after a broken boundary; an intact packet may contain arbitrary marker bytes.
      recovering = true;
      var next = data.Span[(pos + 1)..].IndexOf("liu "u8);
      if (next < 0)
        yield break;
      pos += next + 1;
    }
  }
}

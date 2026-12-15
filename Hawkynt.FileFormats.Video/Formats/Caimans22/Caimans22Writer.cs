using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Caimans22;

/// <summary>Replaces the movie in a caller-supplied Caimans 2.2 cartridge template.</summary>
/// <remarks>
/// Based on the framing contract in mobipeg libavformat/caimans22enc.c, copyright (c) 2026
/// quatric, LGPL-2.1-or-later. The original duration, audio rate and player prefix are required.
/// </remarks>
public sealed class Caimans22Writer : IVideoContainerWriter<Caimans22Writer> {

  private const int _REGION = Caimans22Container.AudioOffset - Caimans22Container.VideoOffset;
  private readonly int _videoIndex;
  private readonly int _audioIndex;
  private readonly int _frameCount;
  private readonly byte[] _prefix;
  private readonly byte[] _tail;
  private readonly byte[] _audio;
  private readonly List<CodedPacket> _video = [];
  private int _audioLength;
  private int _videoLength;

  private Caimans22Writer(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 2)
      throw new NotSupportedException("Caimans 2.2 requires one video and one audio stream.");
    var video = streams.SingleOrDefault(s => s.Kind == MediaStreamKind.Video);
    var audio = streams.SingleOrDefault(s => s.Kind == MediaStreamKind.Audio);
    if (video == null || audio == null || video.Index == audio.Index
      || video.CodecId != "caimans22" || audio.CodecId != Caimans22Container.AudioId
      || video.Width != 240 || video.Height != 160 || video.FrameRate != new Rational(16, 1)
      || audio.SampleRate != Caimans22Container.SampleRate || audio.Channels != 1
      || audio.BitsPerSample != 4)
      throw new NotSupportedException("Caimans 2.2 needs 240x160 at 16 fps and mono 10512 Hz Caimans ADPCM.");

    if (video.ContainerPrivateData.Length != Caimans22Container.VideoOffset
      || !Caimans22Container.HasPlayerPrefix(video.ContainerPrivateData.Span)
      || video.DeclaredFrameCount is not { } count || count < 1 || count > _REGION / 30)
      throw new NotSupportedException("Caimans 2.2 requires the original player template and frame count.");

    this._videoIndex = video.Index;
    this._audioIndex = audio.Index;
    this._frameCount = (int)count;
    this._prefix = video.ContainerPrivateData.ToArray();
    this._tail = audio.ContainerPrivateData.ToArray();
    this._audio = new byte[(this._frameCount * Caimans22Container.SamplesPerFrame + 1) / 2];
  }

  public static string PrimaryExtension => ".gba";
  public static string[] FileExtensions => [".gba"];

  public static Caimans22Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (packet.StreamIndex == this._audioIndex) {
      if (packet.Data.Length > this._audio.Length - this._audioLength)
        throw new InvalidDataException("Caimans 2.2 audio exceeds the template duration.");
      packet.Data.Span.CopyTo(this._audio.AsSpan(this._audioLength));
      this._audioLength += packet.Data.Length;
      return;
    }

    if (packet.StreamIndex != this._videoIndex)
      throw new InvalidDataException("Unknown Caimans 2.2 packet stream.");

    var record = packet.Data.Span;
    if (this._video.Count >= this._frameCount
      || record.Length < 22 || Caimans22Container.RecordLength(record) != record.Length
      || record[11] is not (0x10 or 0x11) || (this._video.Count == 0 && record[11] != 0x10)
      || record.Length > _REGION - this._videoLength - Caimans22Container.Gap
      || packet.ContainerPrivateData.Length is not (0 or Caimans22Container.Gap))
      throw new InvalidDataException("Invalid Caimans 2.2 record, spacer or template capacity.");

    this._video.Add(packet with {
      Data = packet.Data.ToArray(),
      ContainerPrivateData = packet.ContainerPrivateData.ToArray(),
    });
    this._videoLength += record.Length + Caimans22Container.Gap;
  }

  public byte[] Finish() {
    if (this._video.Count != this._frameCount || this._audioLength != this._audio.Length)
      throw new InvalidDataException("Caimans 2.2 requires the original frame count and audio duration.");

    var remaining = _REGION - this._videoLength;
    if (remaining % 2 != 0)
      throw new InvalidDataException("Caimans 2.2 replacement requires even raster padding.");

    var result = new byte[checked(Caimans22Container.AudioOffset + this._audio.Length + this._tail.Length)];
    this._prefix.CopyTo(result, 0);
    var pos = Caimans22Container.VideoOffset;
    for (var i = 0; i < this._video.Count; ++i) {
      var packet = this._video[i];
      var source = packet.Data.Span;
      var extra = 0;
      var lastChunk = 0;
      if (remaining != 0) {
        if ((source.Length & 1) != 0)
          throw new InvalidDataException("Caimans 2.2 replacement requires even record lengths.");
        lastChunk = _LastRaster(source);
        var capacity = Math.Min(ushort.MaxValue - (source.Length - 10),
          ushort.MaxValue - BinaryPrimitives.ReadUInt16LittleEndian(source[(lastChunk + 2)..])) & ~1;
        var units = remaining / 2;
        var records = this._video.Count - i;
        extra = Math.Min(capacity, 2 * (units / records + (units % records == 0 ? 0 : 1)));
        remaining -= extra;
      }

      var record = result.AsSpan(pos, source.Length + extra);
      source.CopyTo(record);
      if (extra != 0) {
        var length = record.Length;
        record[1] = (byte)(length >> 16);
        record[2] = (byte)(length >> 8);
        record[3] = (byte)length;
        BinaryPrimitives.WriteUInt16LittleEndian(record[12..], (ushort)(length - 10));
        var chunkSize = BinaryPrimitives.ReadUInt16LittleEndian(record[(lastChunk + 2)..]);
        BinaryPrimitives.WriteUInt16LittleEndian(record[(lastChunk + 2)..], (ushort)(chunkSize + extra));
      }
      pos += record.Length;
      packet.ContainerPrivateData.Span.CopyTo(result.AsSpan(pos, Caimans22Container.Gap));
      pos += Caimans22Container.Gap;
    }

    if (remaining != 0 || pos != Caimans22Container.AudioOffset)
      throw new InvalidDataException("Caimans 2.2 replacement cannot fill the template with legal raster padding.");

    this._audio.CopyTo(result, Caimans22Container.AudioOffset);
    this._tail.CopyTo(result, Caimans22Container.AudioOffset + this._audio.Length);
    return result;
  }

  private static int _LastRaster(ReadOnlySpan<byte> record) {
    if (record.Length > ushort.MaxValue + 10 || 10 + BinaryPrimitives.ReadUInt16LittleEndian(record[12..]) != record.Length)
      throw new InvalidDataException("Caimans 2.2 padding requires a complete subrecord region.");

    var last = -1;
    for (var pos = 22; pos < record.Length;) {
      if (record.Length - pos < 4)
        throw new InvalidDataException("Truncated Caimans 2.2 subrecord header.");
      var length = BinaryPrimitives.ReadUInt16LittleEndian(record[(pos + 2)..]);
      if (length < 4 || length > record.Length - pos)
        throw new InvalidDataException("Invalid Caimans 2.2 subrecord length.");
      last = pos;
      pos += length;
    }

    if (last < 0 || BinaryPrimitives.ReadUInt16LittleEndian(record[last..]) is not (0x3200 or 0x8200))
      throw new NotSupportedException("Caimans 2.2 replacement padding is supported only after a complete simple raster.");
    var height = BinaryPrimitives.ReadUInt16LittleEndian(record[18..]);
    if (height == 0 || height > 132 || height % 4 != 0
      || BinaryPrimitives.ReadUInt16LittleEndian(record[20..]) != 240
      || record.Length - last - 4 < 60 * (height / 4))
      throw new InvalidDataException("Caimans 2.2 raster must cover the coded rectangle before padding.");
    return last;
  }
}

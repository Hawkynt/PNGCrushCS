using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.MpegVideo;

namespace FileFormat.Dpg;

/// <summary>Writes MPEG-1 video and optional audio into MoonShell DPG0–DPG4.</summary>
/// <remarks>FFmpeg can read extracted elementary streams, not the DPG wrapper itself.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class DpgWriter : IVideoContainerWriter<DpgWriter> {

  private readonly MediaStreamInfo _video;
  private readonly MediaStreamInfo? _audio;
  private readonly int _version;
  private readonly int _pixel;
  private readonly int _fps;
  private readonly int _audioSelector;
  private readonly byte[]? _thumbnail;
  private readonly MemoryStream _videoBytes = new();
  private readonly MemoryStream _audioBytes = new();
  private bool _finished;

  private DpgWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, int? version) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);

    MediaStreamInfo? video = null;
    MediaStreamInfo? audio = null;
    foreach (var stream in streams) {
      if (!stream.CodecPrivateData.IsEmpty || !stream.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException($"DPG cannot carry private stream data for {stream.Codec}.");

      if (stream.Kind == MediaStreamKind.Video && video == null && stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("MPG1")))
        video = stream;
      else if (stream.Kind == MediaStreamKind.Audio && audio == null)
        audio = stream;
      else
        throw new NotSupportedException($"DPG cannot carry additional or incompatible {stream.Kind} stream {stream.Codec}.");
    }

    this._video = video ?? throw new NotSupportedException("DPG requires one MPEG-1 video stream.");
    this._audio = audio;
    if (audio != null && audio.Index == video.Index)
      throw new NotSupportedException("DPG input streams must have distinct indices.");

    var rate = video.FrameRate;
    if (!rate.IsKnown && video.TimeBase.IsKnown)
      rate = new(video.TimeBase.Denominator, video.TimeBase.Numerator);
    if (!rate.IsKnown || rate.Numerator <= 0 || rate.Denominator <= 0)
      throw new NotSupportedException("DPG requires a positive frame rate.");

    var fps = (Int128)rate.Numerator * 256 / rate.Denominator;
    if (fps <= 0 || fps > int.MaxValue)
      throw new NotSupportedException("DPG frame rate does not fit its 8.8-style fixed-point field.");

    this._fps = (int)fps;
    var thumbnail = metadata.CoverArt.FirstOrDefault(c => c.MimeType == DpgContainer.ThumbnailMime);
    this._thumbnail = thumbnail?.Data;
    if (this._thumbnail != null && this._thumbnail.Length != DpgContainer.ThumbnailLength)
      throw new NotSupportedException("DPG4 requires a 256×192 RGB15 thumbnail.");

    this._version = version ?? _MetadataInt(metadata, DpgContainer.VersionKeyword, this._thumbnail == null ? 3 : 4);
    if (this._version is < 0 or > 4)
      throw new NotSupportedException($"Unknown DPG version {this._version}.");
    if (this._version != 4 && this._thumbnail != null)
      throw new NotSupportedException("Only DPG4 can carry a thumbnail.");

    this._pixel = this._version == 0 ? 3 : _MetadataInt(metadata, DpgContainer.PixelKeyword, 3);
    if (this._pixel is < 0 or > 3)
      throw new NotSupportedException($"Unknown DPG RGB pixel selector {this._pixel}.");

    if (audio == null)
      return;
    if (audio.SampleRate <= 0)
      throw new NotSupportedException("DPG audio requires a positive sample rate.");

    var codec = audio.Codec;
    if (codec.EqualsIgnoringCase(CodecTag.FromCharacters("mpga")) || codec.EqualsIgnoringCase(CodecTag.FromCharacters("mp2 ")))
      this._audioSelector = 0;
    else if (codec.EqualsIgnoringCase(CodecTag.FromCharacters("GSM ")) && audio.Channels is 1 or 2)
      this._audioSelector = audio.Channels;
    else if (codec.EqualsIgnoringCase(CodecTag.FromCharacters("vrbs")))
      this._audioSelector = 3;
    else
      throw new NotSupportedException($"DPG does not carry audio codec {audio.CodecId ?? codec.ToString()}.");
  }

  public static string PrimaryExtension => ".dpg";
  public static string[] FileExtensions => [".dpg"];

  public static DpgWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata, null);

  /// <summary>Selects the output version explicitly; the regular registry writer retains it from DPG metadata.</summary>
  public static DpgWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, int version)
    => new(streams, metadata, version);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The DPG writer has already been finished.");

    if (packet.StreamIndex == this._video.Index) {
      var trailer = packet.ContainerPrivateData.Span;
      if (!trailer.IsEmpty && (trailer.Length < 4 || !trailer[^4..].SequenceEqual(new byte[] { 0, 0, 1, 0xB7 })))
        throw new NotSupportedException("DPG cannot carry non-MPEG sequence-end packet private data.");

      this._videoBytes.Write(packet.Data.Span);
      this._videoBytes.Write(trailer);
    } else if (this._audio != null && packet.StreamIndex == this._audio.Index) {
      if (!packet.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException("DPG cannot carry audio packet private data.");

      this._audioBytes.Write(packet.Data.Span);
    } else
      throw new InvalidDataException($"DPG packet references unknown stream {packet.StreamIndex}.");
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The DPG writer has already been finished.");

    this._finished = true;
    var video = this._videoBytes.ToArray();
    if (video.Length < 12 || !video.AsSpan(0, 4).SequenceEqual(new byte[] { 0, 0, 1, 0xB3 })
        || MpegVideoReader.CarriesSequenceExtension(video))
      throw new InvalidDataException("DPG requires an MPEG-1 video sequence header.");

    var width = (video[4] << 4) | (video[5] >> 4);
    var height = ((video[5] & 15) << 8) | video[6];
    if (width is <= 0 or > 256 || height is <= 0 or > 192)
      throw new NotSupportedException($"DPG video dimensions {width}×{height} exceed the Nintendo DS screen.");

    var gops = new List<DpgGopEntry>();
    var frameCount = 0;
    var pendingGop = -1;
    foreach (var (position, code) in MpegVideoReader.StartCodes(video)) {
      if (code == 0xB8)
        pendingGop = position;
      else if (code == 0) {
        if (pendingGop >= 0 && this._version >= 2)
          gops.Add(new(frameCount, pendingGop));
        pendingGop = -1;
        ++frameCount;
      }
    }

    if (frameCount == 0)
      throw new InvalidDataException("DPG video contains no coded pictures.");

    var headerLength = this._version switch { 0 => 36, 1 => 40, 4 => 52 + DpgContainer.ThumbnailLength, _ => 48 };
    var audioLength = checked((int)this._audioBytes.Length);
    var videoAt = checked(headerLength + audioLength);
    var indexAt = checked(videoAt + video.Length);
    var indexLength = checked(gops.Count * 8);
    var output = new byte[checked(indexAt + indexLength)];
    "DPG0"u8.CopyTo(output);
    output[3] += (byte)this._version;
    _Write(output, 4, frameCount);
    _Write(output, 8, this._fps);
    _Write(output, 12, this._audio?.SampleRate ?? 0);
    _Write(output, 16, this._audioSelector);
    _Write(output, 20, headerLength);
    _Write(output, 24, audioLength);
    _Write(output, 28, videoAt);
    _Write(output, 32, video.Length);

    if (this._version == 1)
      _Write(output, 36, this._pixel);
    if (this._version >= 2) {
      _Write(output, 36, indexAt);
      _Write(output, 40, indexLength);
      _Write(output, 44, this._pixel);
    }

    if (this._version == 4) {
      "THM0"u8.CopyTo(output.AsSpan(48));
      if (this._thumbnail != null)
        this._thumbnail.CopyTo(output, 52);
      else
        for (var i = 53; i < headerLength; i += 2)
          output[i] = 128; // Opaque black placeholder when explicitly requesting DPG4 without cover art.
    }

    this._audioBytes.GetBuffer().AsSpan(0, audioLength).CopyTo(output.AsSpan(headerLength));
    video.CopyTo(output, videoAt);
    for (var i = 0; i < gops.Count; ++i) {
      _Write(output, indexAt + i * 8, gops[i].Frame);
      _Write(output, indexAt + i * 8 + 4, gops[i].Offset);
    }

    this._audioBytes.Dispose();
    this._videoBytes.Dispose();
    return output;
  }

  private static void _Write(byte[] data, int offset, int value)
    => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);

  private static int _MetadataInt(VideoMetadata metadata, string key, int fallback) {
    foreach (var entry in metadata.TextEntries)
      if (entry.Keyword == key) {
        if (!int.TryParse(entry.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
          throw new InvalidDataException($"Invalid DPG metadata {key}.");
        return value;
      }

    return fallback;
  }
}

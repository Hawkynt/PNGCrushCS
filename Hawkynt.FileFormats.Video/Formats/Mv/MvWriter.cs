using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Mv;

/// <summary>Writes indexed version-2 ARGB or version-3 SGI Movie packets without re-encoding.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class MvWriter : IVideoContainerWriter<MvWriter> {
  private readonly MediaStreamInfo[] _streams;
  private readonly List<byte[]>[] _packets;
  private readonly long[] _nextPts;
  private readonly string[] _compressions;
  private readonly VideoMetadata _metadata;
  private readonly bool _versionTwo;
  private bool _finished;

  private MvWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    if (streams.Count is < 1 or > 2)
      throw new NotSupportedException("SGI Movie writing requires one video and/or one audio track.");
    this._streams = streams.ToArray();
    this._packets = new List<byte[]>[streams.Count];
    this._nextPts = new long[streams.Count];
    this._compressions = new string[streams.Count];
    this._metadata = metadata;
    this._versionTwo = streams.Any(s => s.Kind == MediaStreamKind.Video && s.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("ARGB")));
    foreach (var entry in metadata.TextEntries) {
      if (!entry.Keyword.StartsWith("MV:", StringComparison.Ordinal))
        continue;
      if (this._versionTwo)
        throw new NotSupportedException("SGI Movie version 2 cannot preserve version-3 parameters.");
      if (!entry.Keyword.StartsWith("MV:global:", StringComparison.Ordinal)
          && !streams.Any(s => entry.Keyword.StartsWith($"MV:track:{s.Index}:", StringComparison.Ordinal)))
        throw new NotSupportedException($"SGI Movie parameter {entry.Keyword} does not name a track.");
    }
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      if (stream.Index != i || streams.Count == 2 && stream.Kind != (i == 0 ? MediaStreamKind.Audio : MediaStreamKind.Video))
        throw new NotSupportedException("SGI Movie requires consecutive stream indices, audio before video.");
      if (!stream.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException("SGI Movie cannot represent foreign container-private stream data.");
      this._packets[i] = [];
      this._compressions[i] = stream.Kind switch {
        MediaStreamKind.Video => _ValidateVideo(stream),
        MediaStreamKind.Audio => _ValidateAudio(stream),
        _ => throw new NotSupportedException($"SGI Movie cannot carry {stream.Kind} streams."),
      };
    }
  }

  public static string PrimaryExtension => MvContainer.PrimaryExtension;
  public static string[] FileExtensions => MvContainer.FileExtensions;

  public static MvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams, metadata);
  }

  private static string _ValidateVideo(MediaStreamInfo stream) {
    if (stream.Width <= 0 || stream.Height <= 0 || stream.FrameRate.Numerator <= 0 || stream.FrameRate.Denominator <= 0
        || !stream.TimeBase.IsKnown
        || (Int128)stream.FrameRate.Numerator * stream.TimeBase.Numerator != (Int128)stream.FrameRate.Denominator * stream.TimeBase.Denominator)
      throw new NotSupportedException("SGI Movie requires positive dimensions and a one-frame time base.");
    if (!stream.CodecPrivateData.IsEmpty && !stream.CodecPrivateData.Span.SequenceEqual("BottomUp"u8))
      throw new NotSupportedException("SGI Movie cannot represent this codec configuration.");
    if (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("ARGB")) && !stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("SGI Movie version 2 cannot represent a BottomUp orientation marker.");
    return stream.Codec.ToString().ToUpperInvariant() switch {
      "MVC1" => "1",
      "ARGB" or "ABGR" => "2",
      "SGIR" or "RLE1" => "3",
      "MJPG" or "JPEG" => "10",
      "MVC2" => "MVC2",
      _ => throw new NotSupportedException($"SGI Movie cannot write video codec {stream.Codec} ({stream.CodecId})."),
    };
  }

  private static string _ValidateAudio(MediaStreamInfo stream) {
    if (stream.Channels <= 0 || stream.SampleRate <= 0 || stream.TimeBase != new Rational(1, stream.SampleRate)
        || !stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("SGI Movie requires PCM geometry and a one-sample time base.");
    if ((stream.Codec.ToString(), stream.BitsPerSample) is not (("P16B", 16) or ("P08S", 8) or ("raw ", 8)))
      throw new NotSupportedException($"SGI Movie cannot write audio codec {stream.Codec} at {stream.BitsPerSample} bits.");
    return "100";
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The SGI Movie writer has been finished.");
    var i = packet.StreamIndex;
    if ((uint)i >= (uint)this._streams.Length)
      throw new InvalidDataException("Invalid SGI Movie packet stream index.");
    if (!packet.ContainerPrivateData.IsEmpty || packet.Fragments.Count != 1 || packet.Fragments[0] != 0)
      throw new NotSupportedException("SGI Movie cannot preserve packet side data or fragments.");
    var stream = this._streams[i];
    var alignment = (long)stream.Channels * (stream.BitsPerSample / 8);
    var duration = stream.Kind == MediaStreamKind.Video ? 1 : packet.Data.Length / alignment;
    if (stream.Kind == MediaStreamKind.Audio && packet.Data.Length % alignment != 0)
      throw new InvalidDataException("SGI Movie audio packet contains an incomplete PCM sample.");
    if (packet.PresentationTimestamp is { } pts && pts != this._nextPts[i]
        || packet.DecodeTimestamp is { } dts && dts != this._nextPts[i]
        || packet.Duration is { } stated && stated != duration)
      throw new NotSupportedException("SGI Movie requires contiguous timestamps from zero.");
    if (stream.Kind == MediaStreamKind.Video && !packet.IsKeyFrame)
      throw new NotSupportedException("SGI Movie writing requires intra video packets.");
    if (this._compressions[i] == "2" && (Int128)stream.Width * stream.Height * 4 != packet.Data.Length)
      throw new InvalidDataException("SGI Movie ABGR packet does not contain a complete raster.");
    this._packets[i].Add(packet.Data.ToArray());
    this._nextPts[i] += duration;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The SGI Movie writer has been finished.");
    this._finished = true;
    if (this._versionTwo)
      return this._FinishTwo();
    using var output = new MemoryStream();
    output.Write("MOVI"u8);
    _U32(output, 3);
    _U32(output, 0);
    var global = new List<(string, string)> {
      ("__NUM_A_TRACKS", this._streams.Any(s => s.Kind == MediaStreamKind.Audio) ? "1" : "0"),
      ("__NUM_I_TRACKS", this._streams.Any(s => s.Kind == MediaStreamKind.Video) ? "1" : "0"),
    };
    if (this._metadata.Title is { } title)
      global.Add(("TITLE", title));
    foreach (var entry in this._metadata.TextEntries)
      if (entry.Keyword.Equals("COMMENT", StringComparison.OrdinalIgnoreCase)) {
        global.Add(("COMMENT", entry.Text));
        break;
      }
    this._AddAnnotations(global, "MV:global:", "__NUM_A_TRACKS", "__NUM_I_TRACKS", "TITLE", "COMMENT");
    _Table(output, global);
    for (var i = 0; i < this._streams.Length; ++i) {
      var stream = this._streams[i];
      var fields = new List<(string, string)> {
        ("__DIR_COUNT", _Number(this._packets[i].Count)),
        ("COMPRESSION", this._compressions[i]),
      };
      if (stream.Kind == MediaStreamKind.Video) {
        fields.Add(("WIDTH", _Number(stream.Width)));
        fields.Add(("HEIGHT", _Number(stream.Height)));
        fields.Add(("FPS", stream.FrameRate.ToDouble().ToString("R", CultureInfo.InvariantCulture)));
        if (!stream.CodecPrivateData.IsEmpty)
          fields.Add(("ORIENTATION", "1101"));
      } else {
        fields.Add(("AUDIO_FORMAT", stream.Codec == CodecTag.FromCharacters("raw ") ? "402" : "401"));
        fields.Add(("NUM_CHANNELS", _Number(stream.Channels)));
        fields.Add(("SAMPLE_RATE", _Number(stream.SampleRate)));
        fields.Add(("SAMPLE_WIDTH", _Number(stream.BitsPerSample / 8)));
      }
      this._AddAnnotations(fields, $"MV:track:{i}:");
      _Table(output, fields);
    }

    var directories = new long[this._streams.Length];
    for (var i = 0; i < directories.Length; ++i) {
      directories[i] = output.Position;
      output.SetLength(checked(output.Position + 16L * this._packets[i].Count));
      output.Position = output.Length;
    }
    var count = this._packets.Max(p => p.Count);
    for (var frame = 0; frame < count; ++frame)
      for (var i = 0; i < this._packets.Length; ++i) {
        if (frame >= this._packets[i].Count)
          continue;
        var payload = this._packets[i][frame];
        var offset = output.Position;
        output.Write(payload);
        var end = output.Position;
        output.Position = directories[i] + frame * 16L;
        _U32(output, checked((uint)offset));
        _U32(output, (uint)payload.Length);
        output.Position = end;
      }
    return output.ToArray();
  }

  private void _AddAnnotations(List<(string Key, string Value)> fields, string prefix, params string[] reserved) {
    foreach (var entry in this._metadata.TextEntries) {
      if (!entry.Keyword.StartsWith(prefix, StringComparison.Ordinal))
        continue;
      var name = entry.Keyword[prefix.Length..];
      if (name.Length is < 1 or > 16 || name.Any(ch => ch is < ' ' or > '~'))
        throw new NotSupportedException($"Invalid SGI Movie parameter name {name}.");
      if (reserved.Contains(name, StringComparer.Ordinal) || fields.Any(f => f.Key == name))
        throw new NotSupportedException($"Duplicate or reserved SGI Movie parameter {name}.");
      if (name == "ORIENTATION" && entry.Text == "1101")
        throw new NotSupportedException("SGI Movie BottomUp orientation must be declared by the codec description.");
      fields.Add((name, entry.Text));
    }
  }

  private byte[] _FinishTwo() {
    var video = this._streams[^1];
    var audio = this._streams.Length == 2 ? this._streams[0] : null;
    var pictures = this._packets[^1];
    var sounds = audio == null ? null : this._packets[0];
    if (sounds != null && sounds.Count != pictures.Count)
      throw new NotSupportedException("SGI Movie version 2 requires one audio packet per video frame.");

    using var output = new MemoryStream();
    output.Write("MOVI"u8);
    ContainerWriterTools.WriteUInt16BigEndian(output, 2);
    _Zeros(output, 10);
    ContainerWriterTools.WriteDoubleBigEndian(output, video.FrameRate.ToDouble());
    ContainerWriterTools.WriteUInt16BigEndian(output, audio == null ? (ushort)2 : (ushort)1);
    _Zeros(output, 2);
    _U32(output, (uint)pictures.Count);
    _U32(output, 2);
    _U32(output, (uint)video.Width);
    _U32(output, (uint)video.Height);
    _Zeros(output, 12);
    if (audio == null)
      _Zeros(output, 24);
    else {
      _U32(output, (uint)audio.SampleRate);
      _U32(output, (uint)(audio.BitsPerSample / 8));
      _U32(output, audio.Codec == CodecTag.FromCharacters("raw ") ? 402u : 401u);
      _U32(output, (uint)audio.Channels);
      _Zeros(output, 8);
    }
    _FixedText(output, this._metadata.Title, 128);
    _FixedText(output, this._metadata.TextEntries.FirstOrDefault(e => e.Keyword.Equals("COMMENT", StringComparison.OrdinalIgnoreCase)).Text, 256);
    _Zeros(output, 128);
    var indexStart = output.Position;
    _Zeros(output, checked(20L * pictures.Count));
    for (var i = 0; i < pictures.Count; ++i) {
      var offset = output.Position;
      var sound = sounds?[i] ?? [];
      output.Write(sound);
      output.Write(pictures[i]);
      var end = output.Position;
      output.Position = indexStart + 20L * i;
      _U32(output, checked((uint)offset));
      _U32(output, (uint)sound.Length);
      _U32(output, (uint)pictures[i].Length);
      output.Position = end;
    }
    return output.ToArray();
  }

  private static void _Zeros(MemoryStream output, long count) {
    output.SetLength(checked(output.Position + count));
    output.Position = output.Length;
  }

  private static void _FixedText(MemoryStream output, string? value, int width) {
    var bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
    if (bytes.Length >= width || bytes.AsSpan().Contains((byte)0))
      throw new NotSupportedException($"SGI Movie version 2 metadata must fit in {width - 1} bytes without NUL.");
    output.Write(bytes);
    _Zeros(output, width - bytes.Length);
  }

  private static string _Number(int value) => value.ToString(CultureInfo.InvariantCulture);

  private static void _U32(Stream stream, uint value) => ContainerWriterTools.WriteUInt32BigEndian(stream, value);

  private static void _Table(Stream stream, List<(string Key, string Value)> fields) {
    _U32(stream, 0);
    _U32(stream, (uint)fields.Count);
    _U32(stream, 0);
    Span<byte> key = stackalloc byte[16];
    foreach (var field in fields) {
      key.Clear();
      Encoding.ASCII.GetBytes(field.Key, key);
      stream.Write(key);
      if (field.Value.Contains('\0'))
        throw new InvalidDataException("SGI Movie parameter values cannot contain an embedded NUL.");
      var value = Encoding.UTF8.GetBytes(field.Value);
      _U32(stream, checked((uint)value.Length + 1));
      stream.Write(value);
      stream.WriteByte(0);
    }
  }
}

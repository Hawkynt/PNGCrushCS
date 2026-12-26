using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Vivo;

/// <summary>Writes a Vivo Active file from already coded packets.</summary>
/// <remarks>
/// The layout is the one Vivo's own producers wrote and FFmpeg's demuxer reads back: a first text
/// record opening <c>Version:Vivo/</c>, with the frame rate, duration, file length and picture size
/// as nine-digit numbers; a second (<c>RecordType:2</c>) giving the picture duration exactly as
/// <c>TimeUnitNumerator</c>/<c>TimeUnitDenominator</c>; for Vivo/2 sound a third
/// (<c>RecordType:03</c>) naming its sampling frequency. Every picture is cut into as many
/// 128-byte type-1 records as fit and one type-2 record carrying the rest, every sound packet into
/// fixed 24-byte (G.723.1) or 40-byte (Siren) records where its length allows and into records with
/// an explicit length where it does not. Each stream numbers its packets modulo sixteen, so two
/// neighbouring packets of one stream never share a number and are never joined on reading.
/// <para/>
/// Vivo states no timestamps; a packet's position is its time. Packets are written in the order
/// they are handed in, and their timestamps are not kept.
/// <para/>
/// The version follows the codecs: H.263 video and G.723.1 sound are Vivo/1, Vivo/2 video and Siren
/// sound are Vivo/2. A file can be one or the other, so H.263 with Siren is refused, as is any other
/// codec.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class VivoWriter : IVideoContainerWriter<VivoWriter> {

  private const int _FIXED_VIDEO = 128;
  private const int _MAXIMUM_STATED_LENGTH = (1 << 14) - 1;
  private const long _MAXIMUM_NUMBER = 999_999_999;

  /// <summary>Header keys this writer states itself, and so does not copy from the metadata.</summary>
  private static readonly HashSet<string> _OwnKeys = [
    "Version", "FPS", "Duration", "Length", "Width", "Height", "TimeUnitNumerator", "TimeUnitDenominator",
    "SamplingFrequency", "NominalBitrate", "RecordType", "TimestampType",
  ];

  private readonly MediaStreamInfo? _video;
  private readonly MediaStreamInfo? _audio;
  private readonly int _version;
  private readonly Rational _timeBase;
  private readonly int _sampleRate;
  private readonly VideoMetadata _metadata;
  private readonly MemoryStream _records = new();
  private long _pictures;
  private long _sounds;
  private bool _finished;

  private VivoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);

    foreach (var stream in streams)
      switch (stream.Kind) {
        case MediaStreamKind.Video when this._video == null:
          this._video = stream;
          break;
        case MediaStreamKind.Audio when this._audio == null:
          this._audio = stream;
          break;
        default:
          throw new NotSupportedException(
            $"Vivo carries one video and one sound stream; stream {stream.Index} ({stream.Kind}) has no place in it.");
      }

    if (this._video == null && this._audio == null)
      throw new NotSupportedException("A Vivo file needs a video or a sound stream.");

    var videoVersion = this._video == null ? 0 : _VideoVersion(this._video.Codec);
    var audioVersion = this._audio == null ? 0 : _AudioVersion(this._audio.Codec);
    if (videoVersion != 0 && audioVersion != 0 && videoVersion != audioVersion)
      throw new NotSupportedException(
        $"Vivo/{videoVersion} video cannot share a file with Vivo/{audioVersion} sound: the version names both codecs.");
    this._version = videoVersion != 0 ? videoVersion : audioVersion;

    var timeBase = Rational.Unknown;
    if (this._video != null) {
      if (this._video.Width is <= 0 or > (int)_MAXIMUM_NUMBER || this._video.Height is <= 0 or > (int)_MAXIMUM_NUMBER)
        throw new NotSupportedException($"A Vivo picture size is stated in the header; {this._video.Width}x{this._video.Height} cannot be.");

      timeBase = this._video.TimeBase.IsKnown ? this._video.TimeBase
        : this._video.FrameRate.IsKnown ? new(this._video.FrameRate.Denominator, this._video.FrameRate.Numerator)
        : Rational.Unknown;
    }

    if (!timeBase.IsKnown)
      timeBase = new(1, 25);
    timeBase = VivoRational.Reduce(timeBase.Numerator, timeBase.Denominator, int.MaxValue);
    if (timeBase.Numerator <= 0 || timeBase.Denominator <= 0 || timeBase.Numerator * 1000 > _MAXIMUM_NUMBER
        || timeBase.Denominator > _MAXIMUM_NUMBER)
      throw new NotSupportedException(
        $"A Vivo picture lasts TimeUnitNumerator/1000 over TimeUnitDenominator, nine digits each; {timeBase} does not fit.");
    this._timeBase = timeBase;

    this._sampleRate = this._audio is { SampleRate: > 0 } ? this._audio.SampleRate : 8000;
    if (this._sampleRate > _MAXIMUM_NUMBER)
      throw new NotSupportedException($"A Vivo sampling frequency of {this._sampleRate} does not fit its nine digits.");

    this._metadata = metadata;
  }

  public static string PrimaryExtension => ".viv";
  public static string[] FileExtensions => [".viv"];

  public static VivoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Vivo writer has already been finished.");

    var data = packet.Data.Span;
    if (this._video != null && packet.StreamIndex == this._video.Index) {
      var sequence = (int)(this._pictures++ & 0xF);
      var at = 0;
      for (; data.Length - at >= _FIXED_VIDEO; at += _FIXED_VIDEO) {
        this._records.WriteByte((byte)(0x10 | sequence));
        this._records.Write(data.Slice(at, _FIXED_VIDEO));
      }

      // The remainder, which is also what an empty picture is: a type-2 record stating nought.
      if (at < data.Length || data.Length == 0)
        this._Stated(2, sequence, data[at..], prefixed: false);
      return;
    }

    if (this._audio != null && packet.StreamIndex == this._audio.Index) {
      var sequence = (int)(this._sounds++ & 0xF);
      var (type, size) = this._version == 1 ? (4, 24) : (3, 40);
      if (data.Length > 0 && data.Length % size == 0) {
        for (var at = 0; at < data.Length; at += size) {
          this._records.WriteByte((byte)((type << 4) | sequence));
          this._records.Write(data.Slice(at, size));
        }
        return;
      }

      if (data.Length == 0) {
        this._Stated(type, sequence, data, prefixed: true);
        return;
      }

      for (var at = 0; at < data.Length; at += _MAXIMUM_STATED_LENGTH)
        this._Stated(type, sequence, data.Slice(at, Math.Min(_MAXIMUM_STATED_LENGTH, data.Length - at)), prefixed: true);
      return;
    }

    throw new InvalidDataException($"This Vivo file has no stream {packet.StreamIndex}.");
  }

  /// <summary>Writes a record with a stated length, cutting the payload where it exceeds fourteen bits.</summary>
  private void _Stated(int type, int sequence, ReadOnlySpan<byte> payload, bool prefixed) {
    do {
      var piece = payload[..Math.Min(_MAXIMUM_STATED_LENGTH, payload.Length)];
      if (prefixed)
        this._records.WriteByte(0x82);
      this._records.WriteByte((byte)((type << 4) | sequence));
      _WriteLength(this._records, piece.Length);
      this._records.Write(piece);
      payload = payload[piece.Length..];
    } while (!payload.IsEmpty);
  }

  private static void _WriteLength(Stream output, int length) {
    if (length < 0x80)
      output.WriteByte((byte)length);
    else {
      output.WriteByte((byte)(0x80 | (length >> 7)));
      output.WriteByte((byte)(length & 0x7F));
    }
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Vivo writer has already been finished.");
    this._finished = true;

    var duration = this._metadata.Duration is { } stated
      ? (long)Math.Round(stated.TotalMilliseconds)
      : this._video != null
        ? this._pictures * this._timeBase.Numerator * 1000 / this._timeBase.Denominator
        : this._sounds * VivoContainer.SirenPacketDuration * 1000 / this._sampleRate;
    if (duration is < 0 or > _MAXIMUM_NUMBER)
      throw new NotSupportedException($"A Vivo duration of {duration} ms does not fit its nine digits.");

    // The header states the file's own length, so it is built twice: the length field is nine digits
    // whatever its value, and the second pass changes nothing but those digits.
    var header = this._Header(duration, 0);
    var length = header.Length + this._records.Length;
    if (length > _MAXIMUM_NUMBER)
      throw new NotSupportedException($"A Vivo file of {length} bytes does not fit the header's nine-digit length.");
    header = this._Header(duration, length);

    using var output = new MemoryStream(checked((int)length));
    output.Write(header);
    this._records.Position = 0;
    this._records.CopyTo(output);
    return output.ToArray();
  }

  private byte[] _Header(long duration, long length) {
    var lines = new List<string> {
      $"Version:Vivo/{this._version}.00",
      "FPS:" + ((double)this._timeBase.Denominator / this._timeBase.Numerator).ToString("00.00", CultureInfo.InvariantCulture),
      $"Duration:{duration:D9}",
      $"Length:{length:D9}",
    };

    if (this._video != null) {
      lines.Add($"Width:{this._video.Width:D9}");
      lines.Add($"Height:{this._video.Height:D9}");
    }

    string? title = this._metadata.Title, author = this._metadata.Artist, timestampType = null;
    var extra = new List<string>();
    foreach (var entry in this._metadata.TextEntries) {
      if (entry.Keyword == "TimestampType") {
        timestampType = entry.Text;
        continue;
      }
      if (_OwnKeys.Contains(entry.Keyword))
        continue;
      if (entry.Keyword == "Title")
        title = null;
      else if (entry.Keyword == "Author")
        author = null;
      extra.Add(_Line(entry.Keyword, entry.Text));
    }

    if (title != null)
      lines.Add(_Line("Title", title));
    if (author != null)
      lines.Add(_Line("Author", author));
    lines.AddRange(extra);

    using var output = new MemoryStream();
    _TextRecords(output, lines);

    var timing = new List<string> { "RecordType:2" };
    if (timestampType != null)
      timing.Add(_Line("TimestampType", timestampType));
    timing.Add($"TimeUnitNumerator:{this._timeBase.Numerator * 1000:D9}");
    timing.Add($"TimeUnitDenominator:{this._timeBase.Denominator:D9}");
    _TextRecords(output, timing);

    if (this._audio != null && (this._version != 1 || this._sampleRate != 8000))
      _TextRecords(output, ["RecordType:03", $"SamplingFrequency:{this._sampleRate:D9}"]);

    return output.ToArray();
  }

  private static string _Line(string key, string value) {
    if (key.Length == 0 || key.AsSpan().IndexOfAny(":\r\n\0") >= 0 || value.AsSpan().IndexOfAny("\r\n\0") >= 0)
      throw new NotSupportedException(
        $"A Vivo header line is 'Key:Value' ending in a line break; the entry '{key}' cannot be written as one.");
    foreach (var c in key + value)
      if (c > 0xFF)
        throw new NotSupportedException($"A Vivo header is 8-bit text; the entry '{key}' holds the character U+{(int)c:X4}.");
    return key + ":" + value;
  }

  /// <summary>Packs lines into as few type-0 records as fit FFmpeg's 1024-byte limit, each opening with a line break.</summary>
  private static void _TextRecords(Stream output, IReadOnlyList<string> lines) {
    var record = new StringBuilder("\r\n");
    foreach (var line in lines) {
      if (2 + line.Length + 2 > VivoContainer.MaximumTextRecord)
        throw new NotSupportedException($"The Vivo header line '{line[..Math.Min(40, line.Length)]}…' is longer than a text record can hold.");
      if (record.Length + line.Length + 2 > VivoContainer.MaximumTextRecord) {
        _TextRecord(output, record.ToString());
        record.Clear().Append("\r\n");
      }
      record.Append(line).Append("\r\n");
    }

    _TextRecord(output, record.ToString());
  }

  private static void _TextRecord(Stream output, string text) {
    var bytes = Encoding.Latin1.GetBytes(text);
    output.WriteByte(0);
    _WriteLength(output, bytes.Length);
    output.Write(bytes);
  }

  private static int _VideoVersion(CodecTag codec)
    => codec.EqualsIgnoringCase(VivoContainer.H263) ? 1
      : codec.EqualsIgnoringCase(VivoContainer.Vivo2Video) ? 2
      : throw new NotSupportedException($"Vivo video is H.263 (Vivo/1) or Vivo/2 video; {codec} is neither.");

  private static int _AudioVersion(CodecTag codec)
    => codec.EqualsIgnoringCase(VivoContainer.G7231) ? 1
      : codec.EqualsIgnoringCase(VivoContainer.Siren) ? 2
      : throw new NotSupportedException($"Vivo sound is G.723.1 (Vivo/1) or Siren (Vivo/2); {codec} is neither.");
}

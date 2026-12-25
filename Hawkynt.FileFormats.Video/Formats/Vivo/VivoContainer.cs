using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Vivo;

/// <summary>
/// A Vivo Active file (<c>.viv</c>): a header of <c>Key:Value</c> text records followed by small
/// typed records carrying H.263 or Vivo/2 video and G.723.1 or Siren sound.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavformat/vivo.c</c> (Daniel Verkamp, LGPL-2.1-or-later). Every
/// record starts with one byte whose high nibble is its type and whose low nibble is a sequence
/// number, optionally preceded by <c>0x82</c> to say that a length follows even for a type whose
/// length is otherwise fixed. Type 0 is text, 1 is 128 bytes of video, 2 is video with a stated
/// length, 3 is 40 bytes of sound and 4 is 24 bytes of sound. A stated length is one or two bytes of
/// seven bits each, the high bit of the first saying a second follows.
/// <para/>
/// A coded unit is cut across as many records as it needs: consecutive records of the same kind
/// (video or sound) carrying the same sequence number are one packet. That is the rule FFmpeg's
/// demuxer applies, and this reader applies it the same way, including FFmpeg's habit of never
/// joining the first record after a mid-stream text record to the ones behind it; the packet
/// boundaries it reports are FFmpeg's packet for packet.
/// <para/>
/// The file states no timestamps. Pictures are counted in the time base the header's
/// <c>TimeUnitNumerator</c>/<c>TimeUnitDenominator</c> or <c>FPS</c> give (1/25 when neither is
/// usable). Vivo/2 sound is counted in steps of 320 samples a packet, as FFmpeg counts it; Vivo/1
/// sound carries no timestamps at all, which is also what FFmpeg reports.
/// <para/>
/// The version decides the codecs: Vivo/1 is H.263 video with G.723.1 sound, everything else Vivo/2
/// video (a RealNetworks/Vivo derivative of H.263 no decoder here reads, tagged <c>VIV2</c>) with
/// Siren sound. Both streams are always declared, as FFmpeg declares them, whether or not the file
/// carries packets for them.
/// </remarks>
[FormatMimeType("video/vnd.vivo")]
public sealed class VivoContainer : IVideoContainerReader<VivoContainer> {

  /// <summary>The longest text record the header parser takes; longer ones are skipped, as FFmpeg does.</summary>
  internal const int MaximumTextRecord = 1024;

  /// <summary>The sound packet duration FFmpeg assigns to every Vivo/2 sound packet.</summary>
  internal const int SirenPacketDuration = 320;

  /// <summary>Tag of the stream a Vivo/1 file's pictures are coded with: plain H.263.</summary>
  public static readonly CodecTag H263 = CodecTag.FromCharacters("H263");

  /// <summary>Tag of the stream a Vivo/2 file's pictures are coded with, for which no decoder exists here.</summary>
  public static readonly CodecTag Vivo2Video = CodecTag.FromCharacters("VIV2");

  /// <summary>Tag of Vivo/1 sound: ITU-T G.723.1.</summary>
  public static readonly CodecTag G7231 = CodecTag.FromCharacters("g723");

  /// <summary>Tag of Vivo/2 sound: Siren.</summary>
  public static readonly CodecTag Siren = CodecTag.FromCharacters("sirn");

  /// <summary>The whole file, as a window rather than a copy.</summary>
  public required ReadOnlyMemory<byte> File { get; init; }

  /// <summary>The major version from the <c>Version:Vivo/</c> line.</summary>
  public required int Version { get; init; }

  /// <summary>Where the first record after the header begins, or the file's length when there is none.</summary>
  public required int DataStart { get; init; }

  /// <summary>The header's <c>Width</c>, or nought.</summary>
  public required int Width { get; init; }

  /// <summary>The header's <c>Height</c>, or nought.</summary>
  public required int Height { get; init; }

  /// <summary>One picture's duration.</summary>
  public required Rational TimeBase { get; init; }

  /// <summary>The header's <c>SamplingFrequency</c>, 8000 when absent.</summary>
  public required int SampleRate { get; init; }

  /// <summary>The header's <c>Duration</c> in milliseconds, or nought.</summary>
  public required long DurationMilliseconds { get; init; }

  /// <summary>Every header line FFmpeg would keep as metadata, in file order.</summary>
  public required IReadOnlyList<TextMetadataEntry> Entries { get; init; }

  // -------- Format identity --------

  public static string PrimaryExtension => ".viv";
  public static string[] FileExtensions => [".viv"];

  /// <summary>
  /// The test FFmpeg's <c>vivo_probe</c> makes: a first record of type 0 and sequence 0, a length of
  /// one or two bytes between 21 and 1024, two bytes of line break and then <c>Version:Vivo/</c>
  /// followed by a major version from 0 to 2.
  /// </summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 1 || header[0] != 0)
      return null;

    var at = 1;
    if (at >= header.Length)
      return null;
    int c = header[at++];
    var length = c & 0x7F;
    if ((c & 0x80) != 0) {
      if (at >= header.Length)
        return null;
      c = header[at++];
      length = (length << 7) | (c & 0x7F);
    }

    if ((c & 0x80) != 0 || length is > MaximumTextRecord or < 21)
      return null;

    at += 2;
    if (header.Length < at + 14 || !header.Slice(at, 13).SequenceEqual("Version:Vivo/"u8))
      return null;

    return header[at + 13] is >= (byte)'0' and <= (byte)'2' ? true : null;
  }

  public static VivoContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static VivoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static VivoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Vivo file not found.", file.FullName);

    return _Open(System.IO.File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(VivoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var isVersionOne = container.Version == 1;
    return [
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = isVersionOne ? H263 : Vivo2Video,
        Width = container.Width,
        Height = container.Height,
        TimeBase = container.TimeBase,
        FrameRate = new(container.TimeBase.Denominator, container.TimeBase.Numerator),
      },
      new() {
        Index = 1,
        Kind = MediaStreamKind.Audio,
        Codec = isVersionOne ? G7231 : Siren,
        SampleRate = container.SampleRate,
        Channels = 1,
        TimeBase = new(1, container.SampleRate),
      },
    ];
  }

  public static VideoMetadata Metadata(VivoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = Streams(container);
    string? title = null, author = null;
    foreach (var entry in container.Entries)
      if (entry.Keyword == "Title")
        title = entry.Text;
      else if (entry.Keyword == "Author")
        author = entry.Text;

    return new() {
      Title = title,
      Artist = author,
      Duration = container.DurationMilliseconds > 0 ? TimeSpan.FromMilliseconds(container.DurationMilliseconds) : null,
      Streams = [new(0, streams[0].Kind, streams[0].Codec), new(1, streams[1].Kind, streams[1].Codec)],
      TextEntries = container.Entries,
    };
  }

  /// <summary>Walks every packet in file order, joining the records each was cut into.</summary>
  /// <remarks>
  /// Every packet that lies wholly in the file is returned before a damaged or truncated record is
  /// reported, by an <see cref="InvalidDataException"/> naming where it is.
  /// </remarks>
  public static IEnumerable<CodedPacket> ReadPackets(VivoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return _Walk(container);
  }

  private static IEnumerable<CodedPacket> _Walk(VivoContainer container) {
    var file = container.File;
    var isVersionOne = container.Version == 1;
    long pictures = 0, sounds = 0;

    if (!TryReadRecord(file.Span, container.DataStart, out var current))
      yield break;

    for (; ; ) {
      // FFmpeg remembers the record it was standing on when asked for a packet, even when that is a
      // text record it then skips, and joins only records matching that remembered one.
      var joinType = current.Type;
      var joinSequence = current.Sequence;

      while (current.Type == 0) {
        _RequirePayload(file.Length, current);
        if (!TryReadRecord(file.Span, current.End, out current))
          yield break;
      }

      _RequirePayload(file.Length, current);
      var isVideo = current.Type <= 2;
      var first = current;
      var total = current.Length;
      List<VivoRecord>? pieces = null;

      var hasNext = TryReadRecord(file.Span, current.End, out var next);
      while (hasNext && joinType != 0 && next.Type != 0 && next.Sequence == joinSequence
             && (next.Type - 1) >> 1 == (joinType - 1) >> 1) {
        _RequirePayload(file.Length, next);
        (pieces ??= [first]).Add(next);
        total += next.Length;
        hasNext = TryReadRecord(file.Span, next.End, out next);
      }

      var data = pieces == null ? file.Slice(first.PayloadAt, first.Length) : _Join(file.Span, pieces, total);
      if (isVideo) {
        yield return new(
          StreamIndex: 0,
          Data: data,
          PresentationTimestamp: pictures,
          DecodeTimestamp: pictures,
          Duration: 1,
          IsKeyFrame: isVersionOne && IsH263IntraPicture(data.Span));
        ++pictures;
      } else if (isVersionOne)
        yield return new(StreamIndex: 1, Data: data, IsKeyFrame: true);
      else {
        var at = sounds * SirenPacketDuration;
        yield return new(1, data, at, at, SirenPacketDuration, true);
        ++sounds;
      }

      if (!hasNext)
        yield break;

      current = next;
    }
  }

  /// <summary>Whether an H.263 picture is intra coded, read from its picture type.</summary>
  /// <remarks>
  /// Vivo states no key frames; the picture itself does. After the 22-bit start code and the 8-bit
  /// temporal reference, bit 9 of a baseline PTYPE is the picture coding type; with the extended
  /// source format 7, PLUSPTYPE's MPPTYPE starts with a three-bit type where nought is intra.
  /// </remarks>
  internal static bool IsH263IntraPicture(ReadOnlySpan<byte> data) {
    if (data.Length < 6)
      return false;

    ulong bits = 0;
    for (var i = 0; i < 8; ++i)
      bits = (bits << 8) | (i < data.Length ? data[i] : 0u);

    int Take(ref int at, int count) {
      var value = (int)((bits >> (64 - at - count)) & ((1UL << count) - 1));
      at += count;
      return value;
    }

    var position = 0;
    if (Take(ref position, 22) != 0x20)
      return false;

    Take(ref position, 8);  // temporal reference
    Take(ref position, 5);  // marker, zero, split screen, document camera, freeze release
    var format = Take(ref position, 3);
    if (format != 7)
      return Take(ref position, 1) == 0;

    var updateFull = Take(ref position, 3);
    if (updateFull == 1)
      position += 18;
    return position + 3 <= 64 && Take(ref position, 3) == 0;
  }

  private static ReadOnlyMemory<byte> _Join(ReadOnlySpan<byte> file, List<VivoRecord> pieces, int total) {
    var joined = new byte[total];
    var at = 0;
    foreach (var piece in pieces) {
      file.Slice(piece.PayloadAt, piece.Length).CopyTo(joined.AsSpan(at));
      at += piece.Length;
    }

    return joined;
  }

  private static void _RequirePayload(int fileLength, VivoRecord record) {
    if (record.End > fileLength)
      throw new InvalidDataException(
        $"The Vivo record at byte {record.At} states {record.Length} byte(s) of payload, but the file ends "
        + $"{fileLength - record.PayloadAt} byte(s) after it begins: the file is truncated.");
  }

  /// <summary>One record's header, as <c>vivo_get_packet_header</c> reads it.</summary>
  internal readonly record struct VivoRecord(int At, int Type, int Sequence, int PayloadAt, int Length) {
    internal int End => this.PayloadAt + this.Length;
  }

  /// <summary>Reads the record header at <paramref name="at"/>; false exactly at the end of the file.</summary>
  internal static bool TryReadRecord(ReadOnlySpan<byte> file, int at, out VivoRecord record) {
    record = default;
    if (at >= file.Length)
      return false;

    var start = at;
    int c = file[at++];
    var stated = false;
    if (c == 0x82) {
      stated = true;
      c = _Byte(file, ref at, start);
    }

    var type = c >> 4;
    var sequence = c & 0xF;
    int length;
    switch (type) {
      case 0: stated = true; length = 0; break;
      case 1: length = 128; break;
      case 2: stated = true; length = 0; break;
      case 3: length = 40; break;
      case 4: length = 24; break;
      default:
        throw new InvalidDataException($"The Vivo record at byte {start} is of type {type}; only types 0 to 4 exist.");
    }

    if (stated) {
      c = _Byte(file, ref at, start);
      length = c & 0x7F;
      if ((c & 0x80) != 0) {
        c = _Byte(file, ref at, start);
        length = (length << 7) | (c & 0x7F);
        if ((c & 0x80) != 0)
          throw new InvalidDataException($"The Vivo record at byte {start} states a length of more than two bytes.");
      }
    }

    record = new(start, type, sequence, at, length);
    return true;
  }

  private static int _Byte(ReadOnlySpan<byte> file, ref int at, int start) {
    if (at >= file.Length)
      throw new InvalidDataException($"The Vivo record header at byte {start} is cut off by the end of the file.");
    return file[at++];
  }

  private static VivoContainer _Open(ReadOnlyMemory<byte> data) {
    if (MatchesSignature(data.Span) != true)
      throw new NotSupportedException(
        "This file does not open with a Vivo text record naming 'Version:Vivo/' and a major version from 0 to 2.");

    var span = data.Span;
    var version = -1;
    int width = 0, height = 0, sampleRate = 8000;
    long duration = 0;
    long timeNumerator = 0, timeDenominator = 0;
    var entries = new List<TextMetadataEntry>();

    var at = 0;
    for (; ; ) {
      if (!TryReadRecord(span, at, out var record)) {
        at = span.Length;
        break;
      }

      if (record.Sequence != 0 || record.Type != 0) {
        at = record.At;
        break;
      }

      _RequirePayload(span.Length, record);
      at = record.End;
      if (record.Length > MaximumTextRecord)
        continue;

      // FFmpeg reads the record as a C string, so a NUL ends it early.
      var text = span.Slice(record.PayloadAt, record.Length);
      var nul = text.IndexOf((byte)0);
      if (nul >= 0)
        text = text[..nul];

      var line = Encoding.Latin1.GetString(text);
      var cursor = 0;
      for (; ; ) {
        var end = line.IndexOf("\r\n", cursor, StringComparison.Ordinal);
        if (end < 0)
          break;

        var whole = line[cursor..end];
        cursor = end + 2;
        if (whole.Length == 0)
          continue;

        var colon = whole.IndexOf(':');
        if (colon < 0)
          continue;

        var key = whole[..colon];
        var value = whole[(colon + 1)..];
        var used = false;
        if (TryParseCInteger(value, out var number)) {
          used = true;
          switch (key) {
            case "Duration": duration = number; break;
            case "Width": width = _Dimension(number); break;
            case "Height": height = _Dimension(number); break;
            case "TimeUnitNumerator": timeNumerator = (int)(number / 1000); break;
            case "TimeUnitDenominator": timeDenominator = (int)number; break;
            case "SamplingFrequency": sampleRate = (int)number; break;
            case "NominalBitrate":
            case "Length":
              break;
            default: used = false; break;
          }
        }

        if (key == "Version") {
          if (!_TryParseVersion(value, out version))
            throw new InvalidDataException($"The Vivo header's version '{value}' does not read as 'Vivo/' and a number.");
          used = true;
        } else if (key == "FPS") {
          if (!_TryParseCDouble(value, out var fps))
            throw new InvalidDataException($"The Vivo header's frame rate '{value}' is not a number.");
          used = true;
          if (timeNumerator == 0 && timeDenominator == 0) {
            var rate = VivoRational.FromDouble(fps, 10000);
            timeNumerator = rate.Denominator;
            timeDenominator = rate.Numerator;
          }
        }

        if (!used) {
          var replaced = false;
          for (var i = 0; i < entries.Count; ++i)
            if (entries[i].Keyword == key) {
              entries[i] = new(key, value);
              replaced = true;
              break;
            }
          if (!replaced)
            entries.Add(new(key, value));
        }
      }
    }

    if (timeNumerator == 0 || timeDenominator == 0) {
      timeNumerator = 1;
      timeDenominator = 25;
    }

    var timeBase = VivoRational.Reduce(timeNumerator, timeDenominator, int.MaxValue);
    if (timeBase.Numerator <= 0 || timeBase.Denominator <= 0)
      timeBase = new(1, 25);

    if (sampleRate <= 0)
      throw new InvalidDataException($"The Vivo header states a sampling frequency of {sampleRate}.");

    return new() {
      File = data,
      // FFmpeg's context starts zeroed, so a header that never states its version is version 0.
      Version = version < 0 ? 0 : version,
      DataStart = at,
      Width = width,
      Height = height,
      TimeBase = timeBase,
      SampleRate = sampleRate,
      DurationMilliseconds = duration,
      Entries = entries,
    };
  }

  /// <summary>A picture side the header may state; anything no picture could have is taken as unstated.</summary>
  private static int _Dimension(long value) => value is > 0 and <= 16384 ? (int)value : 0;

  /// <summary>
  /// Whether the whole of <paramref name="value"/> reads as a base-ten integer the way C's
  /// <c>strtol</c> does it: leading white space, an optional sign, digits. An empty value reads as
  /// nought, because <c>strtol</c> stops at its very first character and that character ends it.
  /// </summary>
  internal static bool TryParseCInteger(string value, out long number) {
    number = 0;
    var at = 0;
    while (at < value.Length && _IsCSpace(value[at]))
      ++at;

    var negative = false;
    if (at < value.Length && value[at] is '+' or '-')
      negative = value[at++] == '-';

    var digits = 0;
    long magnitude = 0;
    while (at < value.Length && value[at] is >= '0' and <= '9') {
      magnitude = magnitude > long.MaxValue / 10 ? long.MaxValue : magnitude * 10 + (value[at] - '0');
      ++at;
      ++digits;
    }

    if (digits == 0)
      return value.Length == 0;

    number = negative ? -magnitude : magnitude;
    return at == value.Length;
  }

  private static bool _IsCSpace(char c) => c is ' ' or '\t' or '\n' or '\v' or '\f' or '\r';

  /// <summary><c>sscanf(value, "Vivo/%d.", &amp;version) == 1</c>.</summary>
  private static bool _TryParseVersion(string value, out int version) {
    version = 0;
    if (!value.StartsWith("Vivo/", StringComparison.Ordinal))
      return false;

    var at = 5;
    while (at < value.Length && _IsCSpace(value[at]))
      ++at;
    var start = at;
    if (at < value.Length && value[at] is '+' or '-')
      ++at;
    var digitsStart = at;
    while (at < value.Length && value[at] is >= '0' and <= '9')
      ++at;
    if (at == digitsStart)
      return false;

    return int.TryParse(value.AsSpan(start, at - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out version);
  }

  /// <summary><c>sscanf(value, "%lf", &amp;d) == 1</c> for the decimal forms a Vivo header writes.</summary>
  private static bool _TryParseCDouble(string value, out double result) {
    result = 0;
    var at = 0;
    while (at < value.Length && _IsCSpace(value[at]))
      ++at;
    var start = at;
    if (at < value.Length && value[at] is '+' or '-')
      ++at;
    var digits = 0;
    while (at < value.Length && value[at] is >= '0' and <= '9') {
      ++at;
      ++digits;
    }
    if (at < value.Length && value[at] == '.') {
      ++at;
      while (at < value.Length && value[at] is >= '0' and <= '9') {
        ++at;
        ++digits;
      }
    }
    if (digits == 0)
      return false;

    var mantissaEnd = at;
    if (at < value.Length && value[at] is 'e' or 'E') {
      var exponent = at + 1;
      if (exponent < value.Length && value[exponent] is '+' or '-')
        ++exponent;
      var exponentDigits = exponent;
      while (exponent < value.Length && value[exponent] is >= '0' and <= '9')
        ++exponent;
      if (exponent > exponentDigits)
        mantissaEnd = exponent;
    }

    return double.TryParse(value.AsSpan(start, mantissaEnd - start), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
  }
}

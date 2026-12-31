using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using FileFormat.Core;
using FileFormat.JpegXs;
using FileFormat.MpegTs;

namespace FileFormat.Codecs.JpegXs;

/// <summary>Whether a picture is coded whole or as two fields, and which of them comes first.</summary>
internal enum JpegXsFields {
  Progressive,
  TopFirst,
  BottomFirst,
}

/// <summary>What a container says of a JPEG XS stream beside the codestreams (see SPEC.md).</summary>
/// <remarks>
/// The same fields travel as the video descriptor of a transport stream, as the header of its access units, and in the
/// boxes of an MP4 sample entry. A stream in this library carries the descriptor or the sample entry as its private data.
/// </remarks>
internal sealed record JpegXsVideoInfo {

  internal static readonly CodecTag Codec = CodecTag.FromCharacters("jxsm");

  internal const int ExtensionDescriptor = 0x3F, VideoDescriptor = 0x14;

  /// <summary>Bytes of a descriptor behind its length, without mastering display metadata.</summary>
  private const int _DESCRIPTOR_SIZE = 30;

  private const int _ACCESS_UNIT_HEADER_SIZE = 30;
  private const int _VISUAL_SAMPLE_ENTRY_SIZE = 86;
  private const byte _DENOMINATOR_1 = 1, _DENOMINATOR_1001 = 2;

  // The transport stream's buffer is that of a 1/160 of a second, and of this model.
  private const int _BUFFERS_PER_SECOND = 160;
  private const byte _BUFFER_MODEL = 2;
  private const byte _UNSPECIFIED = 2;

  internal const int Yuv422 = 0, Yuv444 = 1, Rgb = 2, Yuv420 = 3, YuvAlpha422 = 4, YuvAlpha444 = 5, RgbAlpha = 6;

  public int Width { get; init; }

  /// <summary>Rows of a codestream: of the picture, or of one field.</summary>
  public int CodedHeight { get; init; }

  /// <summary>The highest rate in megabits per second, 0 when nothing is said of it.</summary>
  public uint BitRate { get; init; }

  public JpegXsFields Fields { get; init; }
  public Rational FrameRate { get; init; } = Rational.Unknown;

  /// <summary>Bits of a sample, 0 when nothing is said of them.</summary>
  public int Depth { get; init; }

  /// <summary>The number of the sampling structure, or null when nothing is said of it.</summary>
  public int? Sampling { get; init; }

  public int Profile { get; init; }
  public int Level { get; init; }

  /// <summary>Colour code points of ITU-T H.273, or null when nothing is said of them.</summary>
  public (byte Primaries, byte Transfer, byte Matrix, bool IsFullRange)? Colours { get; init; }

  public int Height => this.Fields == JpegXsFields.Progressive ? this.CodedHeight : 2 * this.CodedHeight;

  public bool NamesRgb => this.Sampling is Rgb or RgbAlpha || this.Colours is { Matrix: 0 };

  public RawImageColorInfo? ColorInfo
    => this.Colours is { } c ? RawImageColorInfo.FromCodePoints(c.Primaries, c.Transfer, c.Matrix, c.IsFullRange) : null;

  /// <summary>Reads what a stream's private data says, or returns null where it is neither a descriptor nor a sample entry.</summary>
  internal static JpegXsVideoInfo? Of(MediaStreamInfo stream) => _OfSampleEntry(stream.CodecPrivateData.Span) ?? OfDescriptors(stream.CodecPrivateData);

  // ------------------------------------------------------------------------------------------
  // Transport stream (Rec. ITU-T H.222.0)
  // ------------------------------------------------------------------------------------------

  internal static JpegXsVideoInfo? OfDescriptors(ReadOnlyMemory<byte> descriptors) {
    foreach (var (tag, body) in ProgramTables.Descriptors(descriptors)) {
      var d = body.Span;
      if (tag != ExtensionDescriptor || d.Length < _DESCRIPTOR_SIZE || d[0] != VideoDescriptor || d[1] != 0)
        continue;

      return (new JpegXsVideoInfo {
        Width = BinaryPrimitives.ReadUInt16BigEndian(d[2..]), CodedHeight = BinaryPrimitives.ReadUInt16BigEndian(d[4..]),
        Profile = BinaryPrimitives.ReadUInt16BigEndian(d[16..]), Level = BinaryPrimitives.ReadUInt16BigEndian(d[18..]),
        Colours = (d[25], d[26], d[27], (d[28] & 0x80) != 0),
      })._WithRates(d[6..]);
    }

    return null;
  }

  /// <summary>Takes in the bit rate, the frame rate and the sample characteristics, which stand together everywhere.</summary>
  private JpegXsVideoInfo _WithRates(ReadOnlySpan<byte> data) {
    var frames = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
    var samples = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
    var numerator = (long)(frames & 0xFFFF);
    var isStated = (samples & 0x8000) != 0;
    return this with {
      BitRate = BinaryPrimitives.ReadUInt32BigEndian(data),
      Fields = (frames >> 30) switch { 1 => JpegXsFields.TopFirst, 2 => JpegXsFields.BottomFirst, _ => JpegXsFields.Progressive },
      FrameRate = numerator == 0 ? Rational.Unknown : (frames >> 24 & 0x3F) switch {
        _DENOMINATOR_1 => new(numerator, 1),
        _DENOMINATOR_1001 => new(numerator * 1000, 1001),
        _ => Rational.Unknown,
      },
      Depth = isStated ? (samples >> 4 & 15) + 1 : 0,
      Sampling = isStated ? samples & 15 : null,
    };
  }

  /// <summary>Writes the bit rate, the frame rate, the sample characteristics, the profile and the level.</summary>
  private void _WriteRates(Span<byte> data) {
    BinaryPrimitives.WriteUInt32BigEndian(data, this.BitRate);
    BinaryPrimitives.WriteUInt32BigEndian(data[4..], this._FrameRateField());
    if (this.Sampling is { } sampling && this.Depth > 0)
      BinaryPrimitives.WriteUInt16BigEndian(data[8..], (ushort)(0x8000 | this.Depth - 1 << 4 | sampling));
    BinaryPrimitives.WriteUInt16BigEndian(data[10..], (ushort)this.Profile);
    BinaryPrimitives.WriteUInt16BigEndian(data[12..], (ushort)this.Level);
  }

  /// <summary>Whether a frame rate is a whole number, or one divided by 1.001, as the frame rate field needs it.</summary>
  internal static bool CanState(Rational rate) => _FrameRateField(rate) != 0;

  private static uint _FrameRateField(Rational rate) {
    if (rate is { IsKnown: true, Numerator: > 0, Denominator: > 0 })
      foreach (var (code, scale) in ((byte, int)[])[(_DENOMINATOR_1, 1000), (_DENOMINATOR_1001, 1001)]) {
        var (frames, rest) = BigInteger.DivRem((BigInteger)rate.Numerator * scale, (BigInteger)rate.Denominator * 1000);
        if (rest.IsZero && frames > 0 && frames <= ushort.MaxValue)
          return ((uint)code << 24) | (uint)frames;
      }

    return 0;
  }

  private uint _FrameRateField() {
    var fields = (uint)this.Fields << 30;
    if (_FrameRateField(this.FrameRate) is var rate and not 0)
      return fields | rate;

    return fields == 0 ? 0u : throw new NotSupportedException(
      $"JPEG XS in a transport stream states whole frame rates and those divided by 1.001; {this.FrameRate} is neither, and without a rate the order of the fields cannot be stated.");
  }

  /// <summary>The video descriptor of a program map table.</summary>
  internal byte[] ToDescriptor() {
    var result = new byte[2 + _DESCRIPTOR_SIZE];
    result[0] = ExtensionDescriptor;
    result[1] = _DESCRIPTOR_SIZE;
    var d = result.AsSpan(2);
    d[0] = VideoDescriptor;
    BinaryPrimitives.WriteUInt16BigEndian(d[2..], checked((ushort)this.Width));
    BinaryPrimitives.WriteUInt16BigEndian(d[4..], checked((ushort)this.CodedHeight));
    this._WriteRates(d[6..]);
    BinaryPrimitives.WriteUInt32BigEndian(d[20..], this.BitRate / _BUFFERS_PER_SECOND);
    d[24] = _BUFFER_MODEL;
    this._WriteColours(d[25..]);
    return result;
  }

  private void _WriteColours(Span<byte> data) {
    var (primaries, transfer, matrix, isFullRange) = this.Colours ?? (_UNSPECIFIED, _UNSPECIFIED, _UNSPECIFIED, false);
    (data[0], data[1], data[2], data[3]) = (primaries, transfer, matrix, (byte)(isFullRange ? 0x80 : 0));
  }

  /// <summary>The header in front of the codestreams of a picture in a transport stream.</summary>
  /// <param name="time">The presentation time in 1/90000 s, which its time code is made of.</param>
  internal byte[] ToAccessUnitHeader(long time) {
    var result = new byte[_ACCESS_UNIT_HEADER_SIZE];
    BinaryPrimitives.WriteInt32BigEndian(result, result.Length);
    "jxes"u8.CopyTo(result.AsSpan(4));
    this._WriteRates(result.AsSpan(8));
    this._WriteColours(result.AsSpan(22));
    var seconds = Math.Max(0, time) / 90_000;
    result[26] = (byte)(seconds / 3600 % 24);
    result[27] = (byte)(seconds / 60 % 60);
    result[28] = (byte)(seconds % 60);
    if (this.FrameRate.IsKnown)
      result[29] = (byte)Math.Min(byte.MaxValue, Math.Floor(Math.Max(0, time) % 90_000 * this.FrameRate.ToDouble() / 90_000 + 1e-6));
    return result;
  }

  /// <summary>How many bytes the header in front of the codestreams of a picture takes, 0 without one.</summary>
  internal static int AccessUnitHeaderSize(ReadOnlySpan<byte> data) {
    if (data.Length < 8 || !data.Slice(4, 4).SequenceEqual("jxes"u8))
      return 0;

    var size = BinaryPrimitives.ReadUInt32BigEndian(data);
    return size >= 8 && size <= data.Length
      ? (int)size
      : throw new System.IO.InvalidDataException($"The header of a JPEG XS access unit states {size} bytes of {data.Length}.");
  }

  // ------------------------------------------------------------------------------------------
  // MP4 sample entry (ISO/IEC 21122-3)
  // ------------------------------------------------------------------------------------------

  private static JpegXsVideoInfo? _OfSampleEntry(ReadOnlySpan<byte> entry) {
    if (entry.Length < _VISUAL_SAMPLE_ENTRY_SIZE || !entry.Slice(4, 4).SequenceEqual("jxsm"u8))
      return null;

    var info = new JpegXsVideoInfo {
      Width = BinaryPrimitives.ReadUInt16BigEndian(entry[32..]), CodedHeight = BinaryPrimitives.ReadUInt16BigEndian(entry[34..]),
    }._WithBoxes(entry[_VISUAL_SAMPLE_ENTRY_SIZE..], true);
    // The entry has the size of the picture, the codestreams that of its fields.
    return info.Fields == JpegXsFields.Progressive ? info : info with { CodedHeight = info.CodedHeight / 2 };
  }

  private JpegXsVideoInfo _WithBoxes(ReadOnlySpan<byte> data, bool isOuter) {
    var result = this;
    while (data.Length >= 8) {
      var size = BinaryPrimitives.ReadUInt32BigEndian(data);
      if (size < 8 || size > data.Length)
        break;

      var body = data[8..(int)size];
      switch (Encoding.Latin1.GetString(data.Slice(4, 4))) {
        case "jpvs" when isOuter:
          result = result._WithBoxes(body, false);
          break;
        case "jpvi" when body.Length == 14:
          result = result._WithRates(body);
          break;
        case "jxpl" when body.Length == 4:
          result = result with { Profile = BinaryPrimitives.ReadUInt16BigEndian(body), Level = BinaryPrimitives.ReadUInt16BigEndian(body[2..]) };
          break;
        case "colr" when body.Length >= 11 && (body.StartsWith("nclx"u8) || body.StartsWith("nclc"u8)):
          result = result with { Colours = (body[5], body[7], body[9], body[0..4].SequenceEqual("nclx"u8) && (body[10] & 0x80) != 0) };
          break;
      }

      data = data[(int)size..];
    }

    return result;
  }

  // ------------------------------------------------------------------------------------------
  // From the codestreams
  // ------------------------------------------------------------------------------------------

  /// <summary>Completes what a stream says of itself by what its first picture shows.</summary>
  internal static JpegXsVideoInfo Complete(MediaStreamInfo stream, ReadOnlyMemory<byte> firstPicture) {
    var known = Of(stream);
    var codestreams = JpegXsPicture.Split(firstPicture);
    var info = codestreams[0].Info;
    var isRgb = info.ColorModel == JpegXsColorModel.Rgb || info.ColorModel == null && known?.NamesRgb == true;
    var rate = known is { FrameRate.IsKnown: true } ? known.FrameRate
      : stream.FrameRate.IsKnown ? stream.FrameRate
      : stream.TimeBase is { IsKnown: true, Numerator: > 0 } clock && clock.Denominator / clock.Numerator <= 1000 ? new(clock.Denominator, clock.Numerator)
      : Rational.Unknown;
    var megabits = rate is { IsKnown: true, Numerator: > 0, Denominator: > 0 }
      ? ((BigInteger)firstPicture.Length * 8 * rate.Numerator + (BigInteger)rate.Denominator * 1_000_000 - 1) / ((BigInteger)rate.Denominator * 1_000_000)
      : BigInteger.Zero;

    return new() {
      Width = info.Width, CodedHeight = info.Height,
      Fields = codestreams.Length == 1 ? JpegXsFields.Progressive : known?.Fields == JpegXsFields.BottomFirst ? JpegXsFields.BottomFirst : JpegXsFields.TopFirst,
      FrameRate = rate, BitRate = known is { BitRate: > 0 } ? known.BitRate : megabits.IsZero || megabits > uint.MaxValue ? uint.MaxValue : (uint)megabits,
      Depth = info.Components[0].BitDepth, Sampling = _SamplingOf(info, isRgb), Profile = info.Profile, Level = info.Level,
      Colours = known?.Colours ?? (isRgb ? (_UNSPECIFIED, _UNSPECIFIED, 0, true) : null),
    };
  }

  /// <summary>The number of a sampling structure, or null where the format gives it none.</summary>
  private static int? _SamplingOf(JpegXsCodestreamInfo info, bool isRgb) {
    if (info.ColorModel is JpegXsColorModel.Gray or JpegXsColorModel.Bayer)
      return null;

    return (info.Components.Length, info.Components[1].SubsamplingX, info.Components[1].SubsamplingY) switch {
      (3, 2, 1) => Yuv422,
      (3, 1, 1) => isRgb ? Rgb : Yuv444,
      (3, 2, 2) => Yuv420,
      (4, 2, 1) => YuvAlpha422,
      (4, 1, 1) => isRgb ? RgbAlpha : YuvAlpha444,
      _ => null,
    };
  }
}

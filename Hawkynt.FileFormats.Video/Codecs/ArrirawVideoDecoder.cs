using System;
using System.IO;
using FileFormat.Codecs.Arriraw;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes ARRIRAW sensor codes without applying camera colour processing.</summary>
/// <remarks>
/// Accepts the legacy 12-bit packed and HDE packet identities, the five RDD 54 MXF coding labels and the
/// two pre-RDD 54 labels of ALEXA Mini / Mini LF recordings.
/// The MXF demuxer must remove picture-start padding and provide the CFA layout UL for packed
/// essence. HDE can derive the CFA phase from its plane IDs when the layout UL is absent.
/// The explicit elementary methods below require the caller to remove wrappers.
/// </remarks>
public sealed class ArrirawVideoDecoder : IVideoCodecDecoder<ArrirawVideoDecoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("ARRI");
  private static readonly CodecTag _PackedTag = CodecTag.FromCharacters("AR12");
  private static readonly CodecTag _HdeTag = CodecTag.FromCharacters("AH12");
  private const string _UL_PREFIX = "urn:smpte:ul:060e2b34.0401010d.04010201.";

  private readonly int _width;
  private readonly int _height;
  private readonly int _precision;
  private readonly bool _swapPairs;
  private readonly bool _hde;
  private readonly RawCfaPattern? _phase;

  private ArrirawVideoDecoder(MediaStreamInfo stream, int precision, bool swapPairs, bool hde, RawCfaPattern? phase) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._precision = precision;
    this._swapPairs = swapPairs;
    this._hde = hde;
    this._phase = phase;
  }

  /// <summary>The registered codec name.</summary>
  public static string CodecName => "ARRIRAW / ARRIRAW HDE";

  internal static bool AcceptsLegacy(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(_Tag) || stream.Codec.EqualsIgnoringCase(_PackedTag))
      && string.Equals(stream.CodecId, "ARRIRAW", StringComparison.OrdinalIgnoreCase)
      && stream.BitsPerPixel == 12;

  internal static bool AcceptsLegacyHde(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_HdeTag)
      && string.Equals(stream.CodecId, "ARRIRAW HDE", StringComparison.OrdinalIgnoreCase)
      && stream.BitsPerPixel == 12;

  private static (int Precision, bool SwapPairs, bool Hde, string Suffix) _MxfMode(CodecTag tag)
    => tag.ToString().ToUpperInvariant() switch {
      "AR12" => (12, true, false, "02010101"),
      "AR1R" => (12, false, false, "02010102"),
      "AR13" => (13, false, false, "02010103"),
      "AH12" => (12, false, true, "02010201"),
      "AH13" => (13, false, true, "02010202"),
      _ => (0, false, false, ""),
    };

  /// <summary>Accepts explicit legacy or RDD 54 MXF coding identities.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (AcceptsLegacy(stream) || AcceptsLegacyHde(stream))
      return true;
    if (stream.Kind != MediaStreamKind.Video)
      return false;
    var mode = _MxfMode(stream.Codec);
    return mode.Precision != 0 && stream.BitsPerPixel == mode.Precision
      && (string.Equals(stream.CodecId, _UL_PREFIX + mode.Suffix, StringComparison.OrdinalIgnoreCase)
          || string.Equals(stream.CodecId, _LegacyLabel(stream.Codec), StringComparison.OrdinalIgnoreCase));
  }

  // Pre-RDD 54 ALEXA Mini / Mini LF recordings: an ARRI-private packed coding label (reverse 12-bit layout)
  // and an earlier 12-bit HDE label. Both are identified by decoding real takes against their twins.
  private static string? _LegacyLabel(CodecTag tag) => tag.ToString().ToUpperInvariant() switch {
    "AR1R" => "urn:smpte:ul:060e2b34.0401010d.0f010202.01010100",
    "AH12" => _UL_PREFIX + "02010203",
    _ => null,
  };

  /// <summary>Creates a decoder for a legacy or MXF ARRIRAW stream.</summary>
  public static ArrirawVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("ARRIRAW requires a matching legacy stream identity or RDD 54 coding label and precision.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > Array.MaxLength / 2)
      throw new InvalidDataException("Invalid ARRIRAW dimensions.");
    if (AcceptsLegacy(stream))
      return new(stream, 12, true, false, RawCfaPattern.Grbg);
    if (AcceptsLegacyHde(stream))
      return new(stream, 12, false, true, _ReadCfaLayout(stream.CodecPrivateData.Span));

    var mode = _MxfMode(stream.Codec);
    var phase = _ReadCfaLayout(stream.CodecPrivateData.Span);
    if (!mode.Hde && phase is null)
      throw new NotSupportedException("Packed MXF ARRIRAW requires its RDD 54 CFA layout UL; the phase cannot be inferred from packed photosite codes.");
    return new(stream, mode.Precision, mode.SwapPairs, mode.Hde, phase);
  }

  private static RawCfaPattern? _ReadCfaLayout(ReadOnlySpan<byte> ul) {
    if (ul.IsEmpty)
      return null;
    // RDD 54 Table 4. The registry version byte may vary without changing the layout.
    ReadOnlySpan<byte> prefix = [0x06, 0x0E, 0x2B, 0x34, 0x04, 0x01, 0x01];
    ReadOnlySpan<byte> tail = [0x0E, 0x17, 0x01, 0x01, 0x01];
    if (ul.Length != 16 || !ul[..7].SequenceEqual(prefix) || !ul.Slice(8, 5).SequenceEqual(tail) || ul[14] != 0 || ul[15] != 0)
      throw new NotSupportedException("Unrecognized ARRIRAW CFA layout UL.");
    return ul[13] switch {
      1 => RawCfaPattern.Grbg,
      2 => RawCfaPattern.Gbrg,
      3 => RawCfaPattern.Bggr,
      4 => RawCfaPattern.Rggb,
      _ => throw new NotSupportedException("Unrecognized ARRIRAW CFA layout UL."),
    };
  }

  /// <summary>Decodes one independent elementary frame.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    frame = this._hde
      ? DecodeHde(data, this._width, this._height, this._precision, this._phase ?? ArrirawHdeEssence.InferPhase(data))
      : DecodePacked(data, this._width, this._height, this._precision, this._phase!.Value, this._swapPairs);
    return true;
  }

  /// <summary>Decodes stripped packed essence; swap adjacent pairs only for ordinary 12-bit packing.</summary>
  public static RawImage DecodePacked(ReadOnlySpan<byte> data, int width, int height, int precision,
    RawCfaPattern phase, bool swapPairs)
    => ArrirawPackedEssence.Decode(data, width, height, precision, swapPairs, phase);

  /// <summary>Decodes a stripped version-1 HDE Bayer elementary stream using the disclosed indicator ranges.</summary>
  public static RawImage DecodeHde(ReadOnlySpan<byte> data, int width, int height, int precision, RawCfaPattern phase)
    => ArrirawHdeEssence.Decode(data, width, height, precision, phase);

  /// <summary>Expands one approximately logarithmic code using RDD 54 equation (1).</summary>
  public static int ExpandPhotositeCode(int code, int precision) => ArrirawLinearization.Expand(code, precision);
}

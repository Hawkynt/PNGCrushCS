using System;
using System.IO;
using FileFormat.Codecs.Arriraw;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes existing ARRIRAW CFA sensor codes as packed or HDE elementary packets.</summary>
/// <remarks>
/// SMPTE RDD 30:2014 and RDD 54:2022 define the packing, RDD 51:2020 the HDE bitstream. The encoder
/// does not synthesize sensor codes from RGB. The registered stream contracts are ordinary 12-bit GRBG
/// packing (AR12 / ARRIRAW) and 12-bit HDE (AH12 / ARRIRAW HDE, any CFA phase). Explicit methods also
/// write reverse 12-bit and 13-bit packing and 13-bit HDE.
/// No vendor decoder has read the output: the ARRI Reference Tool is the oracle that could, and
/// it has not been run. The decoder these packets round-trip through matches ARRI-written packed and
/// HDE twins of the same takes bit for bit.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class ArrirawVideoEncoder : IVideoCodecEncoder<ArrirawVideoEncoder> {
  /// <summary>The encoder ID written into HDE headers; RDD 51 leaves its assignment to Codex, which has not assigned one here.</summary>
  public static ReadOnlySpan<byte> HdeEncoderId => "PNGC"u8;

  private readonly MediaStreamInfo _stream;
  private readonly bool _hde;

  private ArrirawVideoEncoder(MediaStreamInfo stream, bool hde) {
    this._hde = hde;
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = hde ? CodecTag.FromCharacters("AH12") : stream.Codec,
      CodecId = hde ? "ARRIRAW HDE" : "ARRIRAW",
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 12,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  /// <summary>The registered codec name.</summary>
  public static string CodecName => ArrirawVideoDecoder.CodecName;

  /// <summary>The legacy ARRIRAW packet tag.</summary>
  public static CodecTag Codec => CodecTag.FromCharacters("ARRI");

  /// <summary>Accepts the explicit legacy 12-bit ARRIRAW and ARRIRAW HDE stream contracts.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return ArrirawVideoDecoder.AcceptsLegacy(stream) || ArrirawVideoDecoder.AcceptsLegacyHde(stream);
  }

  /// <summary>Creates a packet encoder for a legacy stream contract.</summary>
  public static ArrirawVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The registered ARRIRAW encoder requires a legacy ARRI or AR12 / ARRIRAW, or AH12 / ARRIRAW HDE, 12-bit stream contract.");
    var hde = ArrirawVideoDecoder.AcceptsLegacyHde(stream);
    var samples = (long)stream.Width * stream.Height;
    if (stream.Width < (hde ? 2 : 1) || stream.Height < (hde ? 2 : 1) || samples > Array.MaxLength / 2 || (!hde && (samples & 7) != 0))
      throw new InvalidDataException("Invalid or non-word-aligned ARRIRAW dimensions.");
    return new(stream, hde);
  }

  /// <summary>Encodes one independent frame: GRBG packed, or HDE in the frame's own CFA phase.</summary>
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException("ARRIRAW requires the geometry declared by the stream.");

    var data = this._hde
      ? EncodeHde(frame, 12, frame.CfaInfo?.Pattern ?? throw new InvalidDataException("ARRIRAW HDE requires a CFA mosaic."))
      : EncodePacked(frame, 12, RawCfaPattern.Grbg, swapPairs: true);
    packet = new(this._stream.Index, data,
      PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }

  /// <summary>Describes the elementary packets without generating camera metadata.</summary>
  public MediaStreamInfo DescribeStream() => this._stream;

  /// <summary>Packs existing sensor codes; swap adjacent pairs only for ordinary 12-bit packing.</summary>
  public static byte[] EncodePacked(RawImage frame, int precision, RawCfaPattern phase, bool swapPairs)
    => ArrirawPackedEssence.Encode(frame, precision, swapPairs, phase);

  /// <summary>Encodes existing sensor codes as a version-1 HDE Bayer elementary stream (RDD 51).</summary>
  public static byte[] EncodeHde(RawImage frame, int precision, RawCfaPattern phase)
    => ArrirawHdeEssence.Encode(frame, precision, phase, HdeEncoderId);
}

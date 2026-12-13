using System;
using System.IO;
using FileFormat.Codecs.Arriraw;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes existing ARRIRAW CFA sensor codes as uncompressed elementary packets.</summary>
/// <remarks>
/// SMPTE RDD 30:2014 and RDD 54:2022 define the packing. This encoder creates no camera
/// files or metadata, and does not synthesize sensor codes from RGB or encode HDE.
/// The registered stream contract is ordinary 12-bit GRBG packing. Explicit packing
/// additionally supports reverse 12-bit and 13-bit packets.
/// Verification is limited to specification-derived vectors; no vendor decoder has been run.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class ArrirawVideoEncoder : IVideoCodecEncoder<ArrirawVideoEncoder> {
  private readonly MediaStreamInfo _stream;

  private ArrirawVideoEncoder(MediaStreamInfo stream) {
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = stream.Codec,
      CodecId = "ARRIRAW",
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

  /// <summary>Accepts the explicit legacy 12-bit ARRIRAW stream contract.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return ArrirawVideoDecoder.AcceptsLegacy(stream);
  }

  /// <summary>Creates a packet encoder for the legacy stream contract.</summary>
  public static ArrirawVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The registered ARRIRAW encoder requires a legacy ARRI or AR12 / ARRIRAW 12-bit stream contract.");
    var samples = (long)stream.Width * stream.Height;
    if (stream.Width <= 0 || stream.Height <= 0 || samples > Array.MaxLength / 2 || (samples & 7) != 0)
      throw new InvalidDataException("Invalid or non-word-aligned ARRIRAW dimensions.");
    return new(stream);
  }

  /// <summary>Encodes one independent packed legacy frame.</summary>
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException("ARRIRAW requires the geometry declared by the stream.");

    packet = new(this._stream.Index, EncodePacked(frame, 12, RawCfaPattern.Grbg, swapPairs: true),
      PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }

  /// <summary>Describes the elementary packets without generating camera metadata.</summary>
  public MediaStreamInfo DescribeStream() => this._stream;

  /// <summary>Packs existing sensor codes; swap adjacent pairs only for ordinary 12-bit packing.</summary>
  public static byte[] EncodePacked(RawImage frame, int precision, RawCfaPattern phase, bool swapPairs)
    => ArrirawPackedEssence.Encode(frame, precision, swapPairs, phase);
}

using System;
using System.IO;
using FileFormat.Codecs.Arriraw;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes ARRIRAW sensor codes without applying camera colour processing.</summary>
/// <remarks>
/// The registered stream contract is the legacy 12-bit ARRI / ARRIRAW packet. Other packed and HDE
/// elementary streams are available through the explicit methods below; the caller must remove
/// container headers and padding and supply the correct geometry and CFA phase.
/// </remarks>
public sealed class ArrirawVideoDecoder : IVideoCodecDecoder<ArrirawVideoDecoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("ARRI");

  private readonly int _width;
  private readonly int _height;

  private ArrirawVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  /// <summary>The registered codec name.</summary>
  public static string CodecName => "ARRIRAW / ARRIRAW HDE";

  /// <summary>Accepts the explicit legacy 12-bit ARRIRAW stream contract.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag)
      && string.Equals(stream.CodecId, "ARRIRAW", StringComparison.OrdinalIgnoreCase)
      && stream.BitsPerPixel == 12;
  }

  /// <summary>Creates a decoder for a legacy packed ARRIRAW stream.</summary>
  public static ArrirawVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The registered ARRIRAW decoder requires the legacy ARRI / ARRIRAW 12-bit stream contract.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > Array.MaxLength / 2)
      throw new InvalidDataException("Invalid ARRIRAW dimensions.");
    return new(stream.Width, stream.Height);
  }

  /// <summary>Decodes one independent packed legacy frame.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = DecodePacked(packet.Data.Span, this._width, this._height, 12, RawCfaPattern.Grbg, swapPairs: true);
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

using System;
using System.IO;

namespace FileFormat.Codecs.H265;

/// <summary>
/// Finds which view each eye sees in the three dimensional reference displays information SEI message — ITU-T H.265,
/// clause G.14.2.3.
/// </summary>
internal static class H265EyeAssignment {

  private const int _REFERENCE_DISPLAYS = 176;

  /// <summary>The <c>ViewId</c> of the left and right view for the first display described, or <c>null</c>.</summary>
  internal static (int Left, int Right)? Find(ReadOnlySpan<byte> payload) {
    for (var at = 0; at + 2 < payload.Length;) {
      var type = _ReadExtended(payload, ref at);
      var size = _ReadExtended(payload, ref at);
      if (size > payload.Length - at)
        return null;

      if (type == _REFERENCE_DISPLAYS)
        return _Read(payload.Slice(at, size));

      at += size;
    }

    return null;
  }

  private static (int, int)? _Read(ReadOnlySpan<byte> message) {
    try {
      var reader = new H265BitReader(message);
      reader.ReadUnsignedExpGolomb(); // prec_ref_display_width
      if (reader.ReadFlag())
        reader.ReadUnsignedExpGolomb(); // prec_ref_viewing_dist

      reader.ReadUnsignedExpGolomb(); // num_ref_displays_minus1
      return (reader.ReadUnsignedExpGolomb(), reader.ReadUnsignedExpGolomb());
    } catch (InvalidDataException) {
      // Supplemental information changes no sample; a broken message leaves the eyes unnamed and the pictures alone.
      return null;
    }
  }

  /// <summary>Reads a number written as a run of 255s and a last byte — clause 7.3.5.</summary>
  private static int _ReadExtended(ReadOnlySpan<byte> payload, ref int at) {
    var value = 0;
    while (at < payload.Length) {
      var part = payload[at++];
      value += part;
      if (part != 255)
        break;
    }

    return value;
  }
}

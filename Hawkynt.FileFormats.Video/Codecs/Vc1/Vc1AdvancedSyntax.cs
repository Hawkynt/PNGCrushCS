using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.Vc1;

/// <summary>
/// Writes the Advanced profile framing of SMPTE ST 421 Annex E: start codes, emulation prevention, the sequence
/// header (6.1) and the entry-point header (6.2) of a progressive 4:2:0 stream without HRD, pan-scan, overlap,
/// variable-size transforms or differential quantisation.
/// </summary>
internal static class Vc1AdvancedSyntax {

  /// <summary>A sequence header followed by an entry-point header, each behind its start code.</summary>
  internal static byte[] SequenceAndEntryPoint(int width, int height) {
    if (width < 2 || height < 2 || ((width | height) & 1) != 0 || width > 8192 || height > 8192)
      throw new ArgumentOutOfRangeException(nameof(width), $"{width}x{height} is not an Advanced profile coded size.");

    var sequence = new Vc1BitWriter();
    sequence.WriteBits(3, 2); // PROFILE: Advanced
    sequence.WriteBits(_Level(width, height), 3);
    sequence.WriteBits(1, 2); // COLORDIFF_FORMAT 4:2:0
    sequence.WriteBits(0, 3); // FRMRTQ_POSTPROC
    sequence.WriteBits(0, 5); // BITRTQ_POSTPROC
    sequence.WriteBit(false); // POSTPROCFLAG
    sequence.WriteBits((width >> 1) - 1, 12); // MAX_CODED_WIDTH
    sequence.WriteBits((height >> 1) - 1, 12); // MAX_CODED_HEIGHT
    sequence.WriteBit(false); // PULLDOWN
    sequence.WriteBit(false); // INTERLACE
    sequence.WriteBit(false); // TFCNTRFLAG
    sequence.WriteBit(false); // FINTERPFLAG
    sequence.WriteBit(true); // reserved, one
    sequence.WriteBit(false); // PSF
    sequence.WriteBit(false); // DISPLAY_EXT
    sequence.WriteBit(false); // HRD_PARAM_FLAG

    var entryPoint = new Vc1BitWriter();
    entryPoint.WriteBit(false); // BROKEN_LINK
    entryPoint.WriteBit(true); // CLOSED_ENTRY
    entryPoint.WriteBit(false); // PANSCAN_FLAG
    entryPoint.WriteBit(false); // REFDIST_FLAG
    entryPoint.WriteBit(false); // LOOPFILTER
    entryPoint.WriteBit(false); // FASTUVMC
    entryPoint.WriteBit(false); // EXTENDED_MV
    entryPoint.WriteBits(0, 2); // DQUANT
    entryPoint.WriteBit(false); // VSTRANSFORM
    entryPoint.WriteBit(false); // OVERLAP
    entryPoint.WriteBits(0, 2); // QUANTIZER: implicit from PQINDEX
    entryPoint.WriteBit(false); // CODED_SIZE_FLAG: the sequence's maximum
    entryPoint.WriteBit(false); // RANGE_MAPY_FLAG
    entryPoint.WriteBit(false); // RANGE_MAPUV_FLAG

    return [.. Unit(Vc1DecoderContext.Vc1CodeSeqHdr, sequence), .. Unit(Vc1DecoderContext.Vc1CodeEntryPoint, entryPoint)];
  }

  /// <summary>
  /// One bitstream data unit: its start code, then the payload with a one bit and zero bits up to the byte boundary
  /// appended (so it never ends in a zero byte) and emulation prevention bytes inserted.
  /// </summary>
  internal static byte[] Unit(uint startCode, Vc1BitWriter payload) {
    payload.WriteBit(true);
    var escaped = Escape(payload.ToArray());
    var result = new byte[4 + escaped.Length];
    result[2] = 1;
    result[3] = (byte)startCode;
    escaped.CopyTo(result.AsSpan(4));
    return result;
  }

  /// <summary>Inserts an emulation prevention byte (<c>03</c>) wherever two zero bytes would be followed by one of 00 to 03.</summary>
  internal static byte[] Escape(ReadOnlySpan<byte> payload) {
    var output = new List<byte>(payload.Length + 8);
    var zeros = 0;
    foreach (var value in payload) {
      if (zeros >= 2 && value <= 3) {
        output.Add(3);
        zeros = 0;
      }

      output.Add(value);
      zeros = value == 0 ? zeros + 1 : 0;
    }

    return [.. output];
  }

  /// <summary>The lowest Advanced profile level (Table 2 of ST 421) whose macroblock count holds the picture.</summary>
  private static int _Level(int width, int height) {
    var macroblocks = ((width + 15) >> 4) * ((height + 15) >> 4);
    return macroblocks switch {
      <= 396 => 0,
      <= 1620 => 1,
      <= 3680 => 2,
      <= 8192 => 3,
      _ => 4,
    };
  }
}

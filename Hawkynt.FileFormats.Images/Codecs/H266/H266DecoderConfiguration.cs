using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.H266;

/// <summary>What an ISO file or Matroska says about its H.266 samples: the VvcDecoderConfigurationRecord (ISO/IEC 14496-15, clause 11.2.4.2).</summary>
internal sealed class H266DecoderConfiguration {

  private H266DecoderConfiguration(int lengthSize, List<H266NalUnit> units) {
    this.LengthSize = lengthSize;
    this.Units = units;
  }

  /// <summary>How many bytes state the length of a NAL unit.</summary>
  internal int LengthSize { get; }

  /// <summary>The parameter sets and messages that belong before the first sample.</summary>
  internal IReadOnlyList<H266NalUnit> Units { get; }

  /// <summary>Reads the record without the version and flags the box around it opens with.</summary>
  internal static H266DecoderConfiguration Read(ReadOnlySpan<byte> record) {
    if (record.Length < 2 || record[0] >> 3 != 0x1F)
      throw new InvalidDataException("This is no H.266 decoder configuration record.");

    var lengthSize = (record[0] >> 1 & 3) + 1;
    if (lengthSize == 3)
      throw new InvalidDataException("An H.266 decoder configuration record states lengths of three bytes.");

    var at = 1;
    if ((record[0] & 1) != 0) {
      var sublayers = _Take(record, ref at, 3)[1] >> 4 & 7;
      var constraintBytes = _Take(record, ref at, 1)[0] & 0x3F;
      _Take(record, ref at, 2 + constraintBytes);
      if (sublayers > 1) {
        var flags = _Take(record, ref at, 1)[0];
        for (var i = 0; i < sublayers - 1; ++i)
          if ((flags & 0x80 >> i) != 0)
            _Take(record, ref at, 1);
      }

      _Take(record, ref at, 4 * _Take(record, ref at, 1)[0]);
      _Take(record, ref at, 6);
    }

    var units = new List<H266NalUnit>();
    for (var arrays = _Take(record, ref at, 1)[0]; arrays > 0; --arrays) {
      var type = (H266NalUnitType)(_Take(record, ref at, 1)[0] & 0x1F);
      var count = type is H266NalUnitType.DecodingCapability or H266NalUnitType.OperatingPoint ? 1 : _Take16(record, ref at);
      for (; count > 0; --count)
        units.Add(H266NalUnit.Parse(_Take(record, ref at, _Take16(record, ref at))));
    }

    return new(lengthSize, units);
  }

  private static int _Take16(ReadOnlySpan<byte> record, ref int at) => BinaryPrimitives.ReadUInt16BigEndian(_Take(record, ref at, 2));

  private static ReadOnlySpan<byte> _Take(ReadOnlySpan<byte> record, ref int at, int count) {
    if (count > record.Length - at)
      throw new InvalidDataException("An H.266 decoder configuration record ends early.");

    at += count;
    return record.Slice(at - count, count);
  }
}

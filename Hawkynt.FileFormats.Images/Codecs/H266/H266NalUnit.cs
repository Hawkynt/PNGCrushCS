using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.H266;

/// <summary>What a NAL unit carries (ITU-T H.266, Table 5).</summary>
internal enum H266NalUnitType {
  Trail = 0,
  Stsa = 1,
  Radl = 2,
  Rasl = 3,
  IdrWithRadl = 7,
  IdrNoLeading = 8,
  Cra = 9,
  Gdr = 10,
  OperatingPoint = 12,
  DecodingCapability = 13,
  VideoParameterSet = 14,
  SequenceParameterSet = 15,
  PictureParameterSet = 16,
  PrefixAdaptationParameterSet = 17,
  SuffixAdaptationParameterSet = 18,
  PictureHeader = 19,
  AccessUnitDelimiter = 20,
  EndOfSequence = 21,
  EndOfBitstream = 22,
  PrefixSei = 23,
  SuffixSei = 24,
  FillerData = 25,
}

/// <summary>One NAL unit: its header fields and its payload without emulation prevention bytes.</summary>
internal sealed class H266NalUnit {

  /// <summary>Unescaped positions a byte was removed before; entry points count those bytes.</summary>
  private readonly int[] _removals;

  private H266NalUnit(H266NalUnitType type, int layerId, int temporalId, byte[] payload, int[] removals) {
    this.Type = type;
    this.LayerId = layerId;
    this.TemporalId = temporalId;
    this.Payload = payload;
    this._removals = removals;
  }

  internal H266NalUnitType Type { get; }
  internal int LayerId { get; }
  internal int TemporalId { get; }
  internal byte[] Payload { get; }

  internal bool IsSlice => this.Type <= H266NalUnitType.Gdr;
  internal bool IsIdr => this.Type is H266NalUnitType.IdrWithRadl or H266NalUnitType.IdrNoLeading;
  internal bool IsIrap => this.IsIdr || this.Type == H266NalUnitType.Cra;

  /// <summary>Where a position of the escaped payload lands in <see cref="Payload"/>, and back.</summary>
  internal int Unescaped(long escaped) {
    var removed = 0;
    while (removed < this._removals.Length && this._removals[removed] + removed < escaped)
      ++removed;

    return (int)Math.Min(escaped - removed, this.Payload.Length);
  }

  internal int Escaped(int unescaped) {
    var removed = 0;
    while (removed < this._removals.Length && this._removals[removed] <= unescaped)
      ++removed;

    return unescaped + removed;
  }

  /// <summary>Cuts a byte stream (Annex B) at its start codes.</summary>
  internal static List<H266NalUnit> SplitAnnexB(ReadOnlySpan<byte> data) {
    var units = new List<H266NalUnit>();
    var start = _AfterStartCode(data, 0);
    while (start >= 0) {
      var next = _AfterStartCode(data, start);
      var end = next < 0 ? data.Length : next - 3;
      while (end > start && data[end - 1] == 0)
        --end;

      if (end > start)
        units.Add(Parse(data[start..end]));

      start = next;
    }

    return units;
  }

  /// <summary>Cuts a sample of an ISO file or Matroska, where a length precedes every unit.</summary>
  internal static List<H266NalUnit> SplitLengthPrefixed(ReadOnlySpan<byte> data, int lengthSize) {
    var units = new List<H266NalUnit>();
    for (var at = 0; at + lengthSize <= data.Length;) {
      var length = 0L;
      for (var i = 0; i < lengthSize; ++i)
        length = (length << 8) | data[at++];

      if (length > data.Length - at)
        throw new InvalidDataException(
          $"An H.266 sample states a NAL unit of {length} bytes at offset {at}, but only {data.Length - at} remain.");

      if (length > 0)
        units.Add(Parse(data.Slice(at, (int)length)));

      at += (int)length;
    }

    return units;
  }

  internal static bool LooksLikeAnnexB(ReadOnlySpan<byte> data) => data is [0, 0, 1, _, ..] or [0, 0, 0, 1, ..];

  internal static H266NalUnit Parse(ReadOnlySpan<byte> unit) {
    if (unit.Length < 2)
      throw new InvalidDataException("An H.266 NAL unit is too short for its two header bytes.");

    if ((unit[0] & 0x80) != 0 || (unit[1] & 7) == 0)
      throw new InvalidDataException($"The bytes {unit[0]:X2} {unit[1]:X2} are no H.266 NAL unit header (clause 7.4.2.2).");

    var payload = _Unescape(unit[2..], out var removals);
    return new((H266NalUnitType)(unit[1] >> 3), unit[0] & 0x3F, (unit[1] & 7) - 1, payload, removals);
  }

  private static byte[] _Unescape(ReadOnlySpan<byte> data, out int[] removals) {
    ReadOnlySpan<byte> escape = [0, 0, 3];
    if (data.IndexOf(escape) < 0) {
      removals = [];
      return data.ToArray();
    }

    var result = new byte[data.Length];
    var positions = new List<int>();
    var length = 0;
    var zeros = 0;
    foreach (var value in data) {
      if (zeros >= 2 && value == 3) {
        positions.Add(length);
        zeros = 0;
        continue;
      }

      zeros = value == 0 ? zeros + 1 : 0;
      result[length++] = value;
    }

    removals = [.. positions];
    return result.AsSpan(0, length).ToArray();
  }

  private static int _AfterStartCode(ReadOnlySpan<byte> data, int from) {
    ReadOnlySpan<byte> code = [0, 0, 1];
    var at = data[from..].IndexOf(code);
    return at < 0 ? -1 : from + at + 3;
  }
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Mxf;

namespace FileFormat.Arriraw;

/// <summary>Camera settings for one frame capture, from an RDD 55 supplemental data set.</summary>
/// <remarks>Properties not supplied by the packet are null. The complete encoded set remains available.</remarks>
public sealed record ArrirawFrameCapture {
  /// <summary>Identifier of the originating data stream.</summary>
  public Guid? DataStreamId { get; internal init; }
  /// <summary>Exposure duration in seconds.</summary>
  public Rational? ExposureTime { get; internal init; }
  /// <summary>Number of sensor frames averaged for this picture.</summary>
  public uint? AveragedFrames { get; internal init; }
  /// <summary>Exposure index selected on the camera.</summary>
  public uint? ExposureIndex { get; internal init; }
  /// <summary>Camera-specific neutral density filter index.</summary>
  public ushort? NdFilterIndex { get; internal init; }
  /// <summary>White balance color temperature in kelvin.</summary>
  public ushort? ColorTemperature { get; internal init; }
  /// <summary>Green/magenta correction.</summary>
  public float? Tint { get; internal init; }
  /// <summary>Sensor sampling rate, before averaging; Unknown if explicitly undefined.</summary>
  public Rational? SensorSampleRate { get; internal init; }
  /// <summary>Optical density of the neutral density filter.</summary>
  public float? NdFilterDensity { get; internal init; }
  /// <summary>Recorded checksum; its algorithm is specified separately by the clip descriptor.</summary>
  public uint? ImageChecksum { get; internal init; }
  /// <summary>The entire original KLV set, including any unknown properties.</summary>
  public ReadOnlyMemory<byte> EncodedSet { get; internal init; }
}

/// <summary>Reads RDD 55 frame capture sets carried by an MXF supplemental data packet.</summary>
public static class ArrirawCameraMetadata {
  // RDD 55 Table 32 lists group UL byte 6 as 7F; ST 336 Universal Set encoding replaces it with 01.
  private static ReadOnlySpan<byte> _CaptureKey => [0x06, 0x0E, 0x2B, 0x34, 0x02, 0x01, 0x01, 0x01, 0x0E, 0x17, 0x01, 0x02, 0x0E, 0, 0, 0];
  private static ReadOnlySpan<byte> _FieldPrefix => [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x0E, 0x17, 0x01, 0x02, 0x0E];
  private static ReadOnlySpan<byte> _DataStreamIdKey => [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x01, 0x03, 0x04, 0x0B, 0, 0, 0, 0];

  /// <summary>Enumerates frame capture sets in a supplemental data packet in storage order.</summary>
  /// <remarks>Unknown sets and fields are skipped during interpretation; the input is never modified.
  /// This is a field reader, not a validator of the full camera metadata scheme.</remarks>
  /// <exception cref="InvalidDataException">A KLV is truncated or a recognized field is malformed or duplicated.</exception>
  public static IEnumerable<ArrirawFrameCapture> ReadFrameCaptures(ReadOnlyMemory<byte> packet) {
    while (!packet.IsEmpty) {
      var (key, value, encoded) = _ReadKlv(ref packet);
      if (MxfLabels.Matches(key.Span, _CaptureKey, 16))
        yield return _ReadCapture(value, encoded);
    }
  }

  private static ArrirawFrameCapture _ReadCapture(ReadOnlyMemory<byte> value, ReadOnlyMemory<byte> encoded) {
    var capture = new ArrirawFrameCapture { EncodedSet = encoded };
    var seen = 0u;
    while (!value.IsEmpty) {
      var (key, field, _) = _ReadKlv(ref value);
      var tag = key.Span;
      var index = MxfLabels.Matches(tag, _DataStreamIdKey, 16) ? 10 :
        MxfLabels.Matches(tag, _FieldPrefix, 13) && tag[14] == 0 && tag[15] == 0 ? tag[13] : 0;
      if (index is < 1 or > 10)
        continue;
      // The tenth slot is reserved here for the separately identified DataStreamID UL.
      if (index == 10 && !MxfLabels.Matches(tag, _DataStreamIdKey, 16))
        continue;
      var mask = 1u << index;
      if ((seen & mask) != 0)
        throw new InvalidDataException($"Duplicate RDD 55 frame capture field {index}.");
      seen |= mask;
      var bytes = field.Span;
      var expected = index switch { 1 or 7 => 8, 4 or 5 => 2, 10 => 16, _ => 4 };
      if (bytes.Length != expected)
        throw new InvalidDataException($"RDD 55 frame capture field {index} needs {expected} bytes.");
      capture = index switch {
        1 => capture with { ExposureTime = _Rational(bytes, false) },
        2 => capture with { AveragedFrames = BinaryPrimitives.ReadUInt32BigEndian(bytes) },
        3 => capture with { ExposureIndex = BinaryPrimitives.ReadUInt32BigEndian(bytes) },
        4 => capture with { NdFilterIndex = BinaryPrimitives.ReadUInt16BigEndian(bytes) },
        5 => capture with { ColorTemperature = BinaryPrimitives.ReadUInt16BigEndian(bytes) },
        6 => capture with { Tint = BinaryPrimitives.ReadSingleBigEndian(bytes) },
        7 => capture with { SensorSampleRate = _Rational(bytes, true) },
        8 => capture with { NdFilterDensity = BinaryPrimitives.ReadSingleBigEndian(bytes) },
        9 => capture with { ImageChecksum = BinaryPrimitives.ReadUInt32BigEndian(bytes) },
        10 => capture with { DataStreamId = new Guid(bytes, bigEndian: true) },
        _ => capture,
      };
    }
    return capture;
  }

  private static Rational _Rational(ReadOnlySpan<byte> bytes, bool allowUndefined) {
    var numerator = BinaryPrimitives.ReadInt32BigEndian(bytes);
    var denominator = BinaryPrimitives.ReadInt32BigEndian(bytes[4..]);
    if (allowUndefined && numerator == 0 && denominator == 0)
      return Rational.Unknown;
    if (numerator <= 0 || denominator <= 0)
      throw new InvalidDataException("Invalid RDD 55 frame capture rational.");
    return new(numerator, denominator);
  }

  private static (ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value, ReadOnlyMemory<byte> Encoded)
    _ReadKlv(ref ReadOnlyMemory<byte> remaining) {
    if (remaining.Length < 17 || !remaining.Span[..4].SequenceEqual(MxfLabels.KeyPrefix))
      throw new InvalidDataException("Truncated or invalid RDD 55 universal KLV key.");
    var (length, size) = MxfLabels.ReadBerLength(remaining.Span[16..], 0);
    if (size == 0 || length < 0 || length > remaining.Length - 16 - size)
      throw new InvalidDataException("RDD 55 KLV length exceeds its enclosing set.");
    var offset = 16 + size;
    var total = offset + (int)length;
    var result = (remaining[..16], remaining.Slice(offset, (int)length), remaining[..total]);
    remaining = remaining[total..];
    return result;
  }
}

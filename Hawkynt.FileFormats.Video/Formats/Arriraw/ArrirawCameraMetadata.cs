using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.Mxf;

namespace FileFormat.Arriraw;

/// <summary>Common fields of the RDD 55 camera system state sets.</summary>
public abstract record ArrirawCameraState {
  /// <summary>Identifier of the originating data stream.</summary>
  public Guid? DataStreamId { get; internal init; }
  /// <summary>Original optional ten-byte IEEE 1588 timestamp, or empty if absent.</summary>
  public ReadOnlyMemory<byte> CreationTimestamp { get; internal init; }
  /// <summary>The entire original KLV set, including any unknown properties.</summary>
  public ReadOnlyMemory<byte> EncodedSet { get; internal init; }
}

/// <summary>Camera settings for one frame capture, from an RDD 55 supplemental data set.</summary>
/// <remarks>Properties not supplied by the packet are null. The complete encoded set remains available.</remarks>
public sealed record ArrirawFrameCapture : ArrirawCameraState {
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
}

/// <summary>Position and orientation measurements carried by an RDD 55 supplemental data set.</summary>
public sealed record ArrirawCameraPosition : ArrirawCameraState {
  /// <summary>Second horizontal coordinate in the recorded reference system.</summary>
  public float? XCoordinate { get; internal init; }
  /// <summary>First horizontal coordinate in the recorded reference system.</summary>
  public float? YCoordinate { get; internal init; }
  /// <summary>Camera tilt in degrees.</summary>
  public float? Tilt { get; internal init; }
  /// <summary>Camera roll in degrees.</summary>
  public float? Roll { get; internal init; }
  /// <summary>Vertical coordinate in the recorded reference system.</summary>
  public float? ZCoordinate { get; internal init; }
  /// <summary>Identifier of the geodetic reference system.</summary>
  public string? CoordinateReferenceSystem { get; internal init; }
  /// <summary>Camera pan in degrees.</summary>
  public float? Pan { get; internal init; }
}

/// <summary>Lens settings and raw encoders carried by an RDD 55 supplemental data set.</summary>
public sealed record ArrirawLensConfiguration : ArrirawCameraState {
  /// <summary>Focus distance in millimeters; -1 is infinity.</summary>
  public int? FocusDistanceMetric { get; internal init; }
  /// <summary>Focus distance in thousandths of an inch; -1 is infinity.</summary>
  public int? FocusDistanceImperial { get; internal init; }
  /// <summary>Linear T-stop in thousandths; -2 means closed, -3 nearly closed.</summary>
  public int? LinearIris { get; internal init; }
  /// <summary>Entrance pupil offset in micrometers; -1 is infinity.</summary>
  public int? EntrancePupilOffset { get; internal init; }
  /// <summary>Nominal focal length in micrometers.</summary>
  public int? AxialNominalFocalLength { get; internal init; }
  /// <summary>Effective focal length in micrometers.</summary>
  public int? AxialEffectiveFocalLength { get; internal init; }
  /// <summary>Raw focus lens encoder.</summary>
  public uint? LensRawEncoderValueFocus { get; internal init; }
  /// <summary>Raw focus motor encoder.</summary>
  public uint? MotorRawEncoderValueFocus { get; internal init; }
  /// <summary>Raw iris lens encoder.</summary>
  public uint? LensRawEncoderValueIris { get; internal init; }
  /// <summary>Raw iris motor encoder.</summary>
  public uint? MotorRawEncoderValueIris { get; internal init; }
  /// <summary>Raw focal length lens encoder.</summary>
  public uint? LensRawEncoderValueFocalLength { get; internal init; }
  /// <summary>Raw focal length motor encoder.</summary>
  public uint? MotorRawEncoderValueFocalLength { get; internal init; }
  /// <summary>Whether optical stabilization was applied.</summary>
  public bool? OpticalImageStabilization { get; internal init; }
}

/// <summary>Reads RDD 55 camera state sets carried by an MXF supplemental data packet.</summary>
public static class ArrirawCameraMetadata {
  // RDD 55 tables 28, 30 and 32: replace Groups Register byte 6 (7F) by ST 336 Universal Set coding (01).
  private static ReadOnlySpan<byte> _SetPrefix => [0x06, 0x0E, 0x2B, 0x34, 0x02, 0x01, 0x01, 0x01, 0x0E, 0x17, 0x01, 0x02];
  private static ReadOnlySpan<byte> _FieldPrefix => [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x0E, 0x17, 0x01, 0x02];
  private static ReadOnlySpan<byte> _DataStreamIdKey => [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x01, 0x03, 0x04, 0x0B, 0, 0, 0, 0];
  private static ReadOnlySpan<byte> _CreationTimestampKey => [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x07, 0x02, 0x01, 0x10, 0x01, 0x05, 0, 0];
  private static readonly Encoding _StrictUtf16 = new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);

  /// <summary>Enumerates frame capture sets in a supplemental data packet in storage order.</summary>
  /// <remarks>Unknown sets and fields are skipped during interpretation; the input is never modified.
  /// This is a field reader, not a validator of the full camera metadata scheme.</remarks>
  /// <exception cref="InvalidDataException">A KLV is truncated or a recognized field is malformed or duplicated.</exception>
  public static IEnumerable<ArrirawFrameCapture> ReadFrameCaptures(ReadOnlyMemory<byte> packet) {
    foreach (var (value, encoded) in _ReadSets(packet, 0x0E)) {
      var f = _ReadFields(value, 0x0E, [8, 4, 4, 2, 2, 4, 8, 4, 4]);
      yield return new() {
        EncodedSet = encoded, DataStreamId = f.Id, CreationTimestamp = f.Timestamp,
        ExposureTime = f.Rate(1, false), AveragedFrames = f.U32(2), ExposureIndex = f.U32(3),
        NdFilterIndex = f.U16(4), ColorTemperature = f.U16(5), Tint = f.Float(6),
        SensorSampleRate = f.Rate(7, true), NdFilterDensity = f.Float(8), ImageChecksum = f.U32(9),
      };
    }
  }

  /// <summary>Enumerates camera position and orientation sets in storage order.</summary>
  /// <exception cref="InvalidDataException">A KLV or known field is malformed or duplicated.</exception>
  public static IEnumerable<ArrirawCameraPosition> ReadCameraPositions(ReadOnlyMemory<byte> packet) {
    foreach (var (value, encoded) in _ReadSets(packet, 0x0C)) {
      var f = _ReadFields(value, 0x0C, [4, 4, 4, 4, 4, -1, 4]);
      yield return new() {
        EncodedSet = encoded, DataStreamId = f.Id, CreationTimestamp = f.Timestamp,
        XCoordinate = f.Float(1), YCoordinate = f.Float(2), Tilt = f.Float(3), Roll = f.Float(4),
        ZCoordinate = f.Float(5), CoordinateReferenceSystem = f.Text(6), Pan = f.Float(7),
      };
    }
  }

  /// <summary>Enumerates lens configuration sets in storage order.</summary>
  /// <exception cref="InvalidDataException">A KLV or known field is malformed or duplicated.</exception>
  public static IEnumerable<ArrirawLensConfiguration> ReadLensConfigurations(ReadOnlyMemory<byte> packet) {
    foreach (var (value, encoded) in _ReadSets(packet, 0x0D)) {
      var f = _ReadFields(value, 0x0D, [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 1]);
      yield return new() {
        EncodedSet = encoded, DataStreamId = f.Id, CreationTimestamp = f.Timestamp,
        FocusDistanceMetric = f.I32(1), FocusDistanceImperial = f.I32(2), LinearIris = f.I32(3),
        EntrancePupilOffset = f.I32(4), AxialNominalFocalLength = f.I32(5), AxialEffectiveFocalLength = f.I32(6),
        LensRawEncoderValueFocus = f.U32(7), MotorRawEncoderValueFocus = f.U32(8),
        LensRawEncoderValueIris = f.U32(9), MotorRawEncoderValueIris = f.U32(10),
        LensRawEncoderValueFocalLength = f.U32(11), MotorRawEncoderValueFocalLength = f.U32(12),
        OpticalImageStabilization = f.Boolean(13),
      };
    }
  }

  private static IEnumerable<(ReadOnlyMemory<byte> Value, ReadOnlyMemory<byte> Encoded)> _ReadSets(ReadOnlyMemory<byte> packet, byte group) {
    while (!packet.IsEmpty) {
      var (key, value, encoded) = _ReadKlv(ref packet);
      var tag = key.Span;
      if (MxfLabels.Matches(tag, _SetPrefix, 12) && tag[12] == group && tag[13] == 0 && tag[14] == 0 && tag[15] == 0)
        yield return (value, encoded);
    }
  }

  private sealed class StateFields(int count) {
    public readonly ReadOnlyMemory<byte>?[] Values = new ReadOnlyMemory<byte>?[count];
    public Guid? Id;
    public ReadOnlyMemory<byte> Timestamp;
    public int? I32(int n) => this.Values[n - 1] is { } v ? BinaryPrimitives.ReadInt32BigEndian(v.Span) : null;
    public uint? U32(int n) => this.Values[n - 1] is { } v ? BinaryPrimitives.ReadUInt32BigEndian(v.Span) : null;
    public ushort? U16(int n) => this.Values[n - 1] is { } v ? BinaryPrimitives.ReadUInt16BigEndian(v.Span) : null;
    public float? Float(int n) => this.Values[n - 1] is { } v ? BinaryPrimitives.ReadSingleBigEndian(v.Span) : null;
    public Rational? Rate(int n, bool undefined) => this.Values[n - 1] is { } v ? _Rational(v.Span, undefined) : null;
    public bool? Boolean(int n) => this.Values[n - 1] is { } v
      ? v.Span[0] switch { 0 => false, 1 => true, _ => throw new InvalidDataException("Invalid RDD 55 Boolean.") }
      : null;

    public string? Text(int n) {
      if (this.Values[n - 1] is not { } v)
        return null;
      try {
        var s = _StrictUtf16.GetString(v.Span);
        var end = s.IndexOf('\0');
        return end < 0 ? s : s[..end];
      } catch (DecoderFallbackException e) {
        throw new InvalidDataException("Invalid RDD 55 UTF-16 string.", e);
      }
    }
  }

  private static StateFields _ReadFields(ReadOnlyMemory<byte> value, byte group, ReadOnlySpan<int> widths) {
    var fields = new StateFields(widths.Length);
    while (!value.IsEmpty) {
      var (key, field, _) = _ReadKlv(ref value);
      var tag = key.Span;
      if (MxfLabels.Matches(tag, _DataStreamIdKey, 16)) {
        if (fields.Id.HasValue || field.Length != 16)
          throw new InvalidDataException("Malformed or duplicate RDD 55 DataStreamID.");
        fields.Id = new Guid(field.Span, bigEndian: true);
      } else if (MxfLabels.Matches(tag, _CreationTimestampKey, 16)) {
        if (!fields.Timestamp.IsEmpty || field.Length != 10)
          throw new InvalidDataException("Malformed or duplicate RDD 55 CreationTimestamp.");
        fields.Timestamp = field;
      } else if (MxfLabels.Matches(tag, _FieldPrefix, 12) && tag[12] == group && tag[14] == 0 && tag[15] == 0) {
        var index = tag[13] - 1;
        if ((uint)index >= (uint)widths.Length)
          continue;
        var width = widths[index];
        if (fields.Values[index].HasValue || (width >= 0 ? field.Length != width : (field.Length & 1) != 0))
          throw new InvalidDataException($"Malformed or duplicate RDD 55 group {group:X2} field {index + 1}.");
        fields.Values[index] = field;
      }
    }
    return fields;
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

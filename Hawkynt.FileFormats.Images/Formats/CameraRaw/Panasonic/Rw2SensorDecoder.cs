using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Decodes the sensor data of Panasonic RW2/RWL/RAW files.</summary>
internal static class Rw2SensorDecoder {

  /// <summary>Whether the bytes are a Panasonic or Leica RW2/RWL/RAW (TIFF variant IIU).</summary>
  internal static bool Claims(ReadOnlySpan<byte> data) => false;

  /// <summary>Everything about the sensor except its samples, which are left empty.</summary>
  /// <exception cref="InvalidDataException">The file is truncated or states an impossible geometry.</exception>
  internal static CameraRawSensor ReadHeader(byte[] data) => throw new NotSupportedException("Panasonic RW2/RWL/RAW sensor data is not decoded yet.");

  /// <summary>The sensor with its samples decoded.</summary>
  /// <exception cref="InvalidDataException">The file is truncated, corrupt, or states an impossible geometry.</exception>
  internal static CameraRawSensor Decode(byte[] data) => throw new NotSupportedException("Panasonic RW2/RWL/RAW sensor data is not decoded yet.");
}

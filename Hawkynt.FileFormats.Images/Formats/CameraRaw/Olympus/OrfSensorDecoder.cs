using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Decodes the sensor data of Olympus/OM System ORF files.</summary>
internal static class OrfSensorDecoder {

  /// <summary>Whether the bytes are an Olympus ORF/ORI (TIFF variants IIRO, IIRS, MMOR, or a TIFF whose Make is Olympus/OM).</summary>
  internal static bool Claims(ReadOnlySpan<byte> data) => false;

  /// <summary>Everything about the sensor except its samples, which are left empty.</summary>
  /// <exception cref="InvalidDataException">The file is truncated or states an impossible geometry.</exception>
  internal static CameraRawSensor ReadHeader(byte[] data) => throw new NotSupportedException("Olympus/OM System ORF sensor data is not decoded yet.");

  /// <summary>The sensor with its samples decoded.</summary>
  /// <exception cref="InvalidDataException">The file is truncated, corrupt, or states an impossible geometry.</exception>
  internal static CameraRawSensor Decode(byte[] data) => throw new NotSupportedException("Olympus/OM System ORF sensor data is not decoded yet.");
}

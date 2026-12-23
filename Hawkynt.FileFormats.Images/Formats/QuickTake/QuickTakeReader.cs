using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.CameraRaw;
using FileFormat.Core;

namespace FileFormat.QuickTake;

/// <summary>Reads QuickTake 100 predictive and QuickTake 150 Kodak RADC files.</summary>
public static class QuickTakeReader {

  private readonly record struct Header(int Width, int Height, int Model, int DataOffset) {
    public string Codec => this.Model == 100 ? "QuickTake predictive" : "Kodak RADC";
  }

  internal static bool Claims(ReadOnlySpan<byte> data)
    => data.StartsWith("qktk"u8) || (data.Length >= 6 && data.StartsWith("qktn"u8) && data[4] == 0 && data[5] == 0);

  private static Header _ReadHeader(ReadOnlySpan<byte> data) {
    if (!Claims(data) || data.Length < 554)
      throw new InvalidDataException("Invalid or truncated QuickTake 100/150 header.");

    var height = (int)BinaryPrimitives.ReadUInt16BigEndian(data[544..]);
    var width = (int)BinaryPrimitives.ReadUInt16BigEndian(data[546..]);
    if (height > width)
      (width, height) = (height, width);
    if ((width, height) is not (640, 480) and not (320, 240))
      throw new InvalidDataException("QuickTake dimensions must be 640x480 or 320x240.");

    var offset = BinaryPrimitives.ReadUInt16BigEndian(data[552..]) == 30 ? 738 : 736;
    return new(width, height, data[3] == (byte)'k' ? 100 : 150, offset);
  }

  internal static ImageInfo? ReadInfo(ReadOnlySpan<byte> data) {
    try {
      var header = _ReadHeader(data);
      return new(header.Width, header.Height, 24, "RGB", header.Codec);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Reads the unscaled, linearised GRBG sensor samples without demosaicing.</summary>
  public static CameraRawSensor ReadSensor(ReadOnlySpan<byte> data) {
    var header = _ReadHeader(data);
    return _Decode(data, header);
  }

  private static CameraRawSensor _Decode(ReadOnlySpan<byte> data, Header header) {
    if (data.Length <= header.DataOffset)
      throw new InvalidDataException("QuickTake sensor data is missing.");

    var payload = data[header.DataOffset..];
    var samples = header.Model == 100
      ? QuickTakePredictiveDecoder.Decode(payload, header.Width, header.Height)
      : KodakRadcDecoder.Decode(payload, header.Width, header.Height);
    var bits = header.Model == 100 ? 10 : 14;
    return new() {
      Width = header.Width,
      Height = header.Height,
      Samples = samples,
      BitsPerSample = bits,
      WhiteLevel = (1 << bits) - 1,
      CfaWidth = 2,
      CfaHeight = 2,
      CfaPattern = [1, 0, 2, 1],
      Codec = header.Codec,
    };
  }

  public static QuickTakeFile FromSpan(ReadOnlySpan<byte> data) {
    var header = _ReadHeader(data);
    var sensor = _Decode(data, header);
    var (width, height, rgb) = SensorRenderer.Render(sensor);
    return new() { Model = header.Model, Width = width, Height = height, Sensor = sensor, PixelData = rgb };
  }
}

using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text.Json;
using FileFormat.CameraRaw;
using FileFormat.Core;
using FileFormat.Dng;

namespace FileFormat.Mcraw;

/// <summary>Develops a MotionCam mosaic for display without changing its original sensor samples.</summary>
public static class McrawRendering {

  /// <summary>Returns a camera sensor with calibration from the original MotionCam JSON, or null for other images.</summary>
  public static CameraRawSensor? ToSensor(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Format != PixelFormat.Cfa16 || image.CfaInfo is not { } cfa || image.Metadata is not { } metadata)
      return null;
    string? camera = null;
    string? frame = null;
    foreach (var entry in metadata.TextEntries) {
      if (entry.Keyword == "MotionCam camera JSON")
        camera = entry.Text;
      else if (entry.Keyword == "MotionCam frame JSON")
        frame = entry.Text;
    }
    if (camera == null)
      return null;

    using var cameraJson = JsonDocument.Parse(camera);
    using var frameJson = JsonDocument.Parse(frame ?? "{}");
    var root = cameraJson.RootElement;
    var black = _Array(root, "blackLevel", 4);
    var neutral = _Array(frameJson.RootElement, "asShotNeutral", 3);
    var white = root.TryGetProperty("whiteLevel", out var value) && value.ValueKind == JsonValueKind.Number
      && value.TryGetDouble(out var level) && level is >= 1 and <= 65535
      ? (int)Math.Ceiling(level) : (1 << cfa.BitDepth) - 1;
    var samples = new ushort[checked(image.Width * image.Height)];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = BinaryPrimitives.ReadUInt16LittleEndian(image.PixelData.AsSpan(i * 2));
    return new() {
      Width = image.Width, Height = image.Height, Samples = samples, BitsPerSample = cfa.BitDepth,
      CfaWidth = 2, CfaHeight = 2,
      CfaPattern = cfa.Pattern switch {
        RawCfaPattern.Rggb => [0, 1, 1, 2],
        RawCfaPattern.Grbg => [1, 0, 2, 1],
        RawCfaPattern.Gbrg => [1, 2, 0, 1],
        _ => [2, 1, 1, 0],
      },
      BlackLevels = black == null ? [0] : black.Select(v => (int)Math.Clamp(v, 0, white - 1)).ToArray(),
      WhiteLevel = white,
      WhiteBalance = neutral != null && neutral.All(v => v > 0) ? neutral.Select(v => 1f / v).ToArray() : null,
      ColorMatrix = _Array(root, "colorMatrix1", 9),
      Codec = "MotionCam RAW",
    };
  }

  /// <summary>Develops MotionCam frames to display RGB; other images are returned unchanged.</summary>
  public static RawImage ForDisplay(RawImage image)
    => ToSensor(image) is { } sensor ? DngFile.ToRawImage(new DngFile { Sensor = sensor }) : image;

  private static float[]? _Array(JsonElement root, string name, int length) {
    if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array || array.GetArrayLength() != length)
      return null;
    var result = new float[length];
    var i = 0;
    foreach (var value in array.EnumerateArray()) {
      if (value.ValueKind != JsonValueKind.Number || !value.TryGetSingle(out var number) || !float.IsFinite(number))
        return null;
      result[i++] = number;
    }
    return result;
  }
}

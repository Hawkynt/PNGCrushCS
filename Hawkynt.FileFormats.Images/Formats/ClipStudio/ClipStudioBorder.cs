using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.ClipStudio;

/// <summary>A line of one colour around everything that is on a layer.</summary>
/// <param name="Width">Its width in pixels.</param>
/// <param name="Color">Its colour.</param>
/// <param name="FollowsOpacity">Whether it is as clear as the pixels it surrounds.</param>
internal sealed record ClipStudioBorder(double Width, (byte R, byte G, byte B) Color, bool FollowsOpacity) {

  /// <summary>Wider ones are not drawn.</summary>
  private const double _MaximumWidth = 1024;

  /// <summary>How far the line reaches, with its soft edge.</summary>
  public int Reach => (int)Math.Ceiling(this.Width + 1.5);

  /// <summary>Reads which effects a layer has; those besides the border are only noticed.</summary>
  public static ClipStudioBorder? Read(ReadOnlySpan<byte> data, out bool hasOthers) {
    var parts = _ReadParts(data);
    hasOthers = _IsOn("EffectTone", 0) || _IsOn("EffectWaterEdge", 4) || _IsOn("EffectLine", 4) || _IsOn("EffectTonePosterize", 4);
    if (!_IsOn("EffectEdge", 0))
      return null;

    var edge = parts["EffectEdge"];
    var width = ClipStudioRamp.ReadReal(edge, 4);
    if (width <= 0)
      return null;
    if (width <= _MaximumWidth)
      return new(width, (edge[12], edge[16], edge[20]), !parts.ContainsKey("EffectApplyOpacity") || _IsOn("EffectApplyOpacity", 4));

    hasOthers = true;
    return null;

    bool _IsOn(string name, int offset) => parts.TryGetValue(name, out var part) && part.Length >= offset + 4 && BinaryPrimitives.ReadUInt32BigEndian(part.AsSpan(offset)) != 0;
  }

  private static Dictionary<string, byte[]> _ReadParts(ReadOnlySpan<byte> data) {
    Dictionary<string, byte[]> result = [];
    for (var position = 8; position < data.Length;) {
      var units = ClipStudioRamp.ReadNumber(data, position);
      position += 4;
      if (units > (data.Length - position) / 2)
        throw new InvalidDataException("The effects of a layer are cut off.");

      var name = Encoding.BigEndianUnicode.GetString(data.Slice(position, 2 * (int)units));
      position += 2 * (int)units;

      // The two oldest parts do not tell their size, and newer ones may be larger than they say.
      long end = position + name switch {
        "EffectEdge" => 24L,
        "EffectTone" => 76L,
        _ => Math.Max(ClipStudioRamp.ReadNumber(data, position), 4)
      };
      while (end < data.Length && !_IsName(data[(int)end..]))
        ++end;
      if (end > data.Length)
        throw new InvalidDataException("The effects of a layer are cut off.");

      result.TryAdd(name, data[position..(int)end].ToArray());
      position = (int)end;
    }

    return result;

    static bool _IsName(ReadOnlySpan<byte> data) => data.Length >= 16 && data[..3].IndexOfAnyExcept((byte)0) < 0 && data[3] is >= 6 and <= 64 && data[4..].StartsWith("\0E\0f\0f\0e\0c\0t"u8);
  }

  /// <summary>Draws the line around straight pixels and gives the part of the result that is this much smaller on each side.</summary>
  public byte[] Draw(byte[] pixels, int width, int height) {
    var reach = this.Reach;
    var (innerWidth, innerHeight) = (width - 2 * reach, height - 2 * reach);
    var line = this._Spread(pixels, width, height);
    var result = new byte[4 * innerWidth * innerHeight];
    for (int y = 0, at = 0; y < innerHeight; ++y)
      for (var x = 0; x < innerWidth; ++x, at += 4) {
        var source = 4 * ((y + reach) * width + x + reach);
        var own = pixels[source + 3] / 255f;
        var total = Math.Max(line[y * innerWidth + x], own);
        if (total <= 0)
          continue;

        result[at] = _Mix(pixels[source], this.Color.R);
        result[at + 1] = _Mix(pixels[source + 1], this.Color.G);
        result[at + 2] = _Mix(pixels[source + 2], this.Color.B);
        result[at + 3] = _ToByte(total * 255);

        // The layer hides the line where it has pixels, which only fills up the opacity.
        byte _Mix(byte layer, byte edge) => _ToByte((layer * own + edge * (total - own)) / total);
      }

    return result;

    static byte _ToByte(float value) => (byte)Math.Clamp(MathF.Round(value, MidpointRounding.AwayFromZero), 0, 255);
  }

  /// <summary>For each inner pixel the highest opacity around it, which counts in full up to the width and fades within one more pixel.</summary>
  private float[] _Spread(byte[] pixels, int width, int height) {
    var reach = this.Reach;
    var (innerWidth, innerHeight) = (width - 2 * reach, height - 2 * reach);
    var result = new float[innerWidth * innerHeight];
    var row = new float[width];
    float[] fromLeft = new float[width], fromRight = new float[width];
    for (var sourceY = 0; sourceY < height; ++sourceY) {
      var isEmpty = true;
      for (var x = 0; x < width; ++x) {
        var alpha = pixels[4 * (sourceY * width + x) + 3];
        row[x] = this.FollowsOpacity ? alpha / 255f : alpha > 0 ? 1 : 0;
        isEmpty &= alpha == 0;
      }

      if (isEmpty)
        continue;

      for (var y = Math.Max(sourceY - 2 * reach, 0); y <= Math.Min(sourceY, innerHeight - 1); ++y) {
        double dy = y + reach - sourceY;
        var target = result.AsSpan(y * innerWidth, innerWidth);

        // Where the opacity counts in full, only the highest matters.
        var full = this.Width + 0.5;
        var half = full > Math.Abs(dy) ? (int)Math.Sqrt(full * full - dy * dy) : -1;
        if (half >= 0)
          _TakeHighest(row, half, reach, target, fromLeft, fromRight);

        // The few places to the left and right of that where it fades.
        for (var dx = half + 1; dx <= reach; ++dx) {
          var weight = (float)Math.Clamp(this.Width + 1.5 - Math.Sqrt(dx * dx + dy * dy), 0, 1);
          if (weight <= 0)
            break;

          for (var x = 0; x < innerWidth; ++x)
            target[x] = Math.Max(target[x], Math.Max(row[x + reach - dx], row[x + reach + dx]) * weight);
        }
      }
    }

    return result;
  }

  /// <summary>Takes the highest of 2·<paramref name="half"/>+1 neighbours in a time that does not grow with their number (van Herk, Gil and Werman).</summary>
  private static void _TakeHighest(float[] row, int half, int reach, Span<float> target, float[] fromLeft, float[] fromRight) {
    var size = 2 * half + 1;
    for (var i = 0; i < row.Length; ++i)
      fromLeft[i] = i % size == 0 ? row[i] : Math.Max(fromLeft[i - 1], row[i]);
    for (var i = row.Length - 1; i >= 0; --i)
      fromRight[i] = i % size == size - 1 || i == row.Length - 1 ? row[i] : Math.Max(fromRight[i + 1], row[i]);

    // A stretch of this length begins in one piece and ends in the same or the next one.
    for (var x = 0; x < target.Length; ++x)
      target[x] = Math.Max(target[x], Math.Max(fromRight[x + reach - half], fromLeft[x + reach + half]));
  }
}

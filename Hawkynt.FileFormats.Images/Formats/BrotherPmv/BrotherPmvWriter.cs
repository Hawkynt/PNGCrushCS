using System;
using System.Collections.Generic;
using System.Text;
using FileFormat.Dst;

namespace FileFormat.BrotherPmv;

/// <summary>Writes Brother PMV stitch patterns.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>PmvWriter.py</c> (MIT): its header, its single block of points,
/// its terminator and its length and width lookup tables, constants copied exactly. pyembroidery
/// starts from tenths of a millimetre and scales and centres the pattern; this starts from a
/// pattern already in the file's quarter millimetres and writes its points as they are, so a pattern
/// written here reads back unchanged. Each step along the seam must lie in the six-bit range the
/// reader gives, -31 to 32, and each offset across it in the five-bit range, -15 to 16. Read
/// patterns may step further (random1.pmv holds bytes with the top bit set, which pyembroidery reads
/// as steps of up to 191); those are refused rather than written as something else.
/// </remarks>
public static class BrotherPmvWriter {

  /// <summary>The most points pyembroidery's writer puts in a pattern.</summary>
  public const int MaximumPoints = 100;

  private static readonly (int Length, int Other)[] _LengthTable = [
    (0, 0), (10, 71), (20, 143), (40, 214), (60, 286), (80, 357), (100, 429), (120, 500), (140, 571),
    (160, 714), (180, 786), (200, 857), (250, 1000), (300, 1286), (350, 1429), (400, 1571), (450, 1786),
    (500, 2000),
  ];

  public static byte[] ToBytes(BrotherPmvFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var points = new List<(int Step, int Offset)>();
    var x = 0;
    var minY = int.MaxValue;
    var maxY = int.MinValue;
    foreach (var stitch in file.Stitches) {
      if (stitch.Command == DstCommand.End)
        break;
      if (stitch.Command != DstCommand.Stitch)
        throw new ArgumentException($"PMV holds stitches only, not a {stitch.Command}.", nameof(file));

      var step = stitch.X - x;
      var offset = -stitch.Y;
      if (step is < -31 or > 32)
        throw new ArgumentException($"PMV steps along the seam by -31 to 32; this pattern steps {step}.", nameof(file));
      if (offset is < -15 or > 16)
        throw new ArgumentException($"PMV offsets across the seam by -15 to 16; this pattern reaches {offset}.", nameof(file));

      points.Add((step, offset));
      x = stitch.X;
      minY = Math.Min(minY, offset);
      maxY = Math.Max(maxY, offset);
    }

    if (points.Count == 0)
      throw new ArgumentException("PMV needs at least one stitch.", nameof(file));
    if (points.Count > MaximumPoints)
      throw new ArgumentException($"PMV holds at most {MaximumPoints} points; this pattern has {points.Count}.", nameof(file));

    var output = new List<byte>();
    output.AddRange(Encoding.ASCII.GetBytes("#PMV0001"));
    output.AddRange(Encoding.ASCII.GetBytes(new string('.', 36)));
    output.AddRange([
      0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01,
      0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
      0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
      0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00,
    ]);

    _U16(output, points.Count);
    _U16(output, points.Count * 2);
    foreach (var (step, offset) in points) {
      output.Add((byte)(step < 0 ? step + 64 : step));
      output.Add((byte)(offset < 0 ? offset + 32 : offset));
    }

    _U16(output, 0);
    _U16(output, 256);
    output.AddRange([0x00, 0x00, 0x00, 0x00, 0x05, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00]);
    _U16(output, 256);
    output.Add(0);
    output.Add(0);

    output.Add((byte)(_LengthTable.Length - 1));
    output.Add((byte)_LengthTable.Length);
    foreach (var (length, other) in _LengthTable) {
      _U16(output, length);
      _U16(output, other);
    }

    var widthRange = maxY - minY;
    if (widthRange == 0) {
      output.Add(0);
      output.Add(1);
      _U16(output, 8192);
      _U16(output, 1000);
    } else {
      const int steps = 15;
      var secondStep = 28000.0 / widthRange / (steps - 1);
      output.Add(steps - 1);
      output.Add(steps);
      for (var i = 0; i < steps; ++i) {
        _U16(output, 50 * i);
        _U16(output, (int)Math.Round(secondStep * i, MidpointRounding.ToEven));
      }
    }

    _U16(output, 0x12);
    output.AddRange(new byte[16]);
    return [.. output];
  }

  private static void _U16(List<byte> output, int value) {
    output.Add((byte)value);
    output.Add((byte)(value >> 8));
  }
}

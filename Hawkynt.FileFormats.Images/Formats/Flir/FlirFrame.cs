using System.Collections.Generic;

namespace FileFormat.Flir;

/// <summary>One FFF frame: its sensor counts, its calibration, and every record it holds.</summary>
public sealed record FlirFrame {
  public int Width { get; init; }
  public int Height { get; init; }
  /// <summary>The stored sensor counts, row by row, exactly as the camera recorded them.</summary>
  public ushort[] Counts { get; init; } = [];
  public FlirRawEncoding Encoding { get; init; }
  /// <summary>The calibration, or null where the frame carries no CameraInfo record.</summary>
  public FlirCameraInfo? CameraInfo { get; init; }
  /// <summary>Embedded pictures that are JPEG or PNG files (visual camera previews), in directory order.</summary>
  public IReadOnlyList<byte[]> Previews { get; init; } = [];
  /// <summary>Every non-empty record of the frame's directory, in directory order, unknown types included.</summary>
  public IReadOnlyList<FlirRecord> Records { get; init; } = [];
  /// <summary>Whether the frame's directory is big-endian.</summary>
  public bool BigEndianDirectory { get; init; }
  /// <summary>The FFF header's file-format version (100–199).</summary>
  public int FormatVersion { get; init; }
  /// <summary>The header's creator string ("FLIR", "ResearchIR", "RTP", …).</summary>
  public string Creator { get; init; } = string.Empty;

  public ushort this[int x, int y] => this.Counts[y * this.Width + x];

  /// <summary>The blackbody temperature in kelvin at a pixel, or null without calibration.</summary>
  public double? KelvinAt(int x, int y) => this.CameraInfo?.ToKelvin(this[x, y]);

  /// <summary>The object temperature in kelvin at a pixel after atmospheric and window compensation, or null.</summary>
  public double? CompensatedKelvinAt(int x, int y) => this.CameraInfo?.ToKelvinCompensated(this[x, y]);
}

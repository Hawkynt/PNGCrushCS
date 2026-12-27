using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace FileFormat.FreeSurferMgh;

/// <summary>Writes FreeSurfer volumes, plain or under gzip.</summary>
public static class FreeSurferMghWriter {

  private const int _SCAN_PARAMETERS_SIZE = 5 * sizeof(float);

  /// <summary>Writes a volume, under gzip where <see cref="FreeSurferMghFile.IsCompressed"/> says so.</summary>
  public static byte[] ToBytes(FreeSurferMghFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var start = _Start(file);
    var footer = _Footer(file);
    if (!file.IsCompressed)
      return [.. start, .. file.Voxels, .. footer];

    using var result = new MemoryStream();
    using (var gzip = new GZipStream(result, CompressionLevel.Optimal, leaveOpen: true)) {
      gzip.Write(start);
      gzip.Write(file.Voxels);
      gzip.Write(footer);
    }

    return result.ToArray();
  }

  private static byte[] _Start(FreeSurferMghFile file) {
    if (file.Intent is < 0 or > 0xFFFF)
      throw new ArgumentException($"What a volume is for takes sixteen bits, and {file.Intent} does not fit.", nameof(file));

    // The flag is what says whether there is a geometry, so it follows the geometry and not what was once read.
    var hasFlag = file.RasFlag > 0;
    var flag = file.Geometry != null == hasFlag ? file.RasFlag : (short)(hasFlag ? 0 : 1);
    var header = new FreeSurferMghHeader(file.Intent, file.Width, file.Height, file.Depth, file.StatedFrames, file.DataType, file.DegreesOfFreedom, flag);

    var result = new byte[FreeSurferMghHeader.Size];
    header.WriteTo(result);
    if (FreeSurferMghHeader.TryParse(result, out _) is { } problem)
      throw new ArgumentException(problem, nameof(file));
    if (file.Voxels.Length != header.VoxelBytes)
      throw new ArgumentException($"The voxels take {header.VoxelBytes} bytes, and there are {file.Voxels.Length}.", nameof(file));

    var rest = result.AsSpan(FreeSurferMghHeader.GeometryOffset);
    file.Unused.AsSpan(0, Math.Min(file.Unused.Length, rest.Length)).CopyTo(rest);
    if (file.Geometry is { } geometry)
      FreeSurferMghHeader.WriteGeometry(rest, geometry);

    return result;
  }

  private static byte[] _Footer(FreeSurferMghFile file) {
    // Tags are found by coming after the scan parameters, so with any there have to be both.
    if (file.ScanParameters is not { } scan) {
      if (file.Tags.Count == 0 && file.TrailingData.Length == 0)
        return [];

      scan = default;
    }

    var size = _SCAN_PARAMETERS_SIZE + (long)file.TrailingData.Length;
    foreach (var tag in file.Tags)
      size += tag.Size;

    var result = new byte[checked((int)size)];
    ReadOnlySpan<float> values = [scan.RepetitionTime, scan.FlipAngle, scan.EchoTime, scan.InversionTime, scan.FieldOfView];
    for (var i = 0; i < values.Length; ++i)
      BinaryPrimitives.WriteSingleBigEndian(result.AsSpan(i * sizeof(float)), values[i]);

    var rest = result.AsSpan(_SCAN_PARAMETERS_SIZE);
    foreach (var tag in file.Tags)
      rest = tag.WriteTo(rest);

    file.TrailingData.CopyTo(rest);
    return result;
  }
}

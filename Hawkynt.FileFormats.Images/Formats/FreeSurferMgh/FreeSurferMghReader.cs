using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace FileFormat.FreeSurferMgh;

/// <summary>Reads FreeSurfer volumes, plain (.mgh) or under gzip (.mgz).</summary>
public static class FreeSurferMghReader {

  /// <summary>How many bytes one of a Deflate stream can become at most.</summary>
  private const int _LARGEST_RATIO = 1032;

  /// <summary>A ceiling on what may follow the voxels, so that gzip cannot fill memory.</summary>
  private const int _LARGEST_FOOTER = 256 << 20;

  /// <summary>How much of a gzip stream is looked at for the header, which is among the first bytes.</summary>
  private const int _PEEK_WINDOW = 4 << 10;

  private const int _SCAN_PARAMETERS = 5;

  /// <summary>Reads a volume from a file.</summary>
  public static FreeSurferMghFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("FreeSurfer volume not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Reads a volume from bytes.</summary>
  public static FreeSurferMghFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a volume from bytes.</summary>
  public static FreeSurferMghFile FromSpan(ReadOnlySpan<byte> data) {
    if (IsGzip(data))
      return _FromGzip(data);

    var header = _Header(data);
    var end = FreeSurferMghHeader.Size + (long)header.VoxelBytes;
    if (end > data.Length)
      throw _CutOff(header, data.Length - FreeSurferMghHeader.Size);

    return _Build(header, data[..FreeSurferMghHeader.Size], data[FreeSurferMghHeader.Size..(int)end].ToArray(), data[(int)end..], false);
  }

  internal static bool IsGzip(ReadOnlySpan<byte> data) => data.Length >= 3 && data[0] == 0x1F && data[1] == 0x8B && data[2] == 8;

  /// <summary>The start of a volume, from under gzip where there is one; as much as the bytes give up.</summary>
  internal static ReadOnlySpan<byte> Peek(ReadOnlySpan<byte> data) {
    if (!IsGzip(data))
      return data;

    var header = new byte[FreeSurferMghHeader.EssentialSize];
    var length = 0;
    try {
      using var gzip = _Open(data[..Math.Min(data.Length, _PEEK_WINDOW)]);
      while (length < header.Length && gzip.Read(header, length, header.Length - length) is > 0 and var read)
        length += read;
    } catch (Exception failure) when (failure is InvalidDataException or IOException) {
      // A detector is handed the first few bytes of a file, so the stream ends where it ends.
    }

    return header.AsSpan(0, length);
  }

  private static GZipStream _Open(ReadOnlySpan<byte> data) => new(new MemoryStream(data.ToArray(), false), CompressionMode.Decompress);

  private static FreeSurferMghHeader _Header(ReadOnlySpan<byte> data) {
    if (FreeSurferMghHeader.TryParse(data, out var header) is { } problem)
      throw new InvalidDataException(problem);
    if (data.Length < FreeSurferMghHeader.Size)
      throw new InvalidDataException($"A FreeSurfer volume has a header of {FreeSurferMghHeader.Size} bytes, and here are {data.Length}.");

    return header;
  }

  private static InvalidDataException _CutOff(FreeSurferMghHeader header, long there)
    => new($"A volume of {header.Width}x{header.Height}x{header.Depth} voxels of type {header.DataType} in {header.ActualFrames} frames takes {header.VoxelBytes} bytes, and here are {there}.");

  private static FreeSurferMghFile _FromGzip(ReadOnlySpan<byte> data) {
    using var gzip = _Open(data);
    var start = new byte[FreeSurferMghHeader.Size];
    var header = _Header(start.AsSpan(0, _Fill(gzip, start)));

    // What cannot be in the stream is not worth making room for.
    if (header.VoxelBytes > (Int128)data.Length * _LARGEST_RATIO)
      throw new InvalidDataException($"The header states {header.VoxelBytes} bytes of voxels, more than a gzip stream of {data.Length} can hold.");

    var voxels = new byte[(int)header.VoxelBytes];
    var length = _Fill(gzip, voxels);
    if (length < voxels.Length)
      throw _CutOff(header, length);

    using var footer = new MemoryStream();
    var buffer = new byte[16 << 10];
    while (_Fill(gzip, buffer) is > 0 and var read) {
      if (footer.Length + read > _LARGEST_FOOTER)
        throw new InvalidDataException($"More than {_LARGEST_FOOTER >> 20} MiB follow the voxels.");

      footer.Write(buffer, 0, read);
    }

    return _Build(header, start, voxels, footer.GetBuffer().AsSpan(0, (int)footer.Length), true);
  }

  private static int _Fill(GZipStream gzip, Span<byte> target) {
    try {
      return gzip.ReadAtLeast(target, target.Length, throwOnEndOfStream: false);
    } catch (Exception failure) when (failure is InvalidDataException or IOException) {
      throw new InvalidDataException($"The gzip around this volume does not unpack: {failure.Message}", failure);
    }
  }

  private static FreeSurferMghFile _Build(FreeSurferMghHeader header, ReadOnlySpan<byte> start, byte[] voxels, ReadOnlySpan<byte> footer, bool isCompressed) {
    // The footer is optional, and one that is cut off says as much as is left of it.
    FreeSurferMghScanParameters? scan = null;
    if (footer.Length >= sizeof(float)) {
      Span<float> values = stackalloc float[_SCAN_PARAMETERS];
      values.Clear();
      for (var i = 0; i < Math.Min(_SCAN_PARAMETERS, footer.Length / sizeof(float)); ++i)
        values[i] = BinaryPrimitives.ReadSingleBigEndian(footer[(i * sizeof(float))..]);

      scan = new(values[0], values[1], values[2], values[3], values[4]);
    }

    var rest = footer.Length > _SCAN_PARAMETERS * sizeof(float) ? footer[(_SCAN_PARAMETERS * sizeof(float))..] : [];
    var tags = FreeSurferMghTag.ReadAll(rest, out var length);

    return new() {
      Width = header.Width,
      Height = header.Height,
      Depth = header.Depth,
      StatedFrames = header.Frames,
      DataType = header.DataType,
      Voxels = voxels,
      Intent = header.Intent,
      DegreesOfFreedom = header.DegreesOfFreedom,
      RasFlag = header.RasFlag,
      Geometry = header.RasFlag > 0 ? FreeSurferMghHeader.ReadGeometry(start[FreeSurferMghHeader.GeometryOffset..]) : null,
      Unused = start[FreeSurferMghHeader.GeometryOffset..].ToArray(),
      ScanParameters = scan,
      Tags = tags,
      TrailingData = rest[length..].ToArray(),
      IsCompressed = isCompressed,
    };
  }
}

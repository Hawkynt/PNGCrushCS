using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Png;

namespace FileFormat.Sng;

/// <summary>Reads Scriptable Network Graphics.</summary>
public static class SngReader {

  /// <summary>Reads the file at this path.</summary>
  public static SngFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SNG file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Reads what is left of a stream.</summary>
  public static SngFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  /// <summary>Reads a file held in memory.</summary>
  public static SngFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a file held in memory.</summary>
  public static SngFile FromSpan(ReadOnlySpan<byte> data) {
    var compiler = new SngCompiler(_BehindFirstLine(data));
    return new() { Picture = compiler.Compile() };
  }

  /// <summary>Reads the size and the kind of pixels from the first block.</summary>
  internal static ImageInfo? ReadInfo(ReadOnlySpan<byte> data) {
    try {
      return new SngCompiler(_BehindFirstLine(data)).CompileInfo();
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static ReadOnlySpan<byte> _BehindFirstLine(ReadOnlySpan<byte> data) {
    if (!data.StartsWith("#SNG"u8))
      throw new InvalidDataException("SNG: the file does not start with #SNG.");

    var end = data.IndexOf((byte)'\n');
    return end < 0 ? default : data[end..];
  }
}

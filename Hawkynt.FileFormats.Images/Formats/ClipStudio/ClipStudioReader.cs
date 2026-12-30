using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.ClipStudio;

/// <summary>Reads documents of CLIP STUDIO PAINT from bytes, streams, or file paths.</summary>
public static class ClipStudioReader {

  public static ClipStudioFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("CLIP STUDIO PAINT document not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static ClipStudioFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static ClipStudioFile FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static ClipStudioFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data, new(data));
  }
}

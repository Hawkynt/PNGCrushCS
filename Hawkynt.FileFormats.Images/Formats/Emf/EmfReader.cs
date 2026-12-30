using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Emf;

/// <summary>Reads EMF files from bytes, streams, or file paths.</summary>
/// <remarks>
/// A file that only wraps one picture gives that picture back, pixel for pixel. Any other is
/// played, at the size its header states for the device it was recorded on.
/// </remarks>
public static class EmfReader {

  public static EmfFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("EMF file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static EmfFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static EmfFile FromSpan(ReadOnlySpan<byte> data) {
    _ = EmfFrame.Validate(data);
    return EmfFile.Wrap(EmfWrappedPicture.TryRead(data) ?? EmfPlayer.Render(data));
  }

  public static EmfFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }
}

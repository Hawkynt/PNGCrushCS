using System;
using System.IO;

namespace FileFormat.VtkImage;

/// <summary>Reads VTK image data, legacy or XML.</summary>
public static class VtkImageReader {

  /// <summary>Files larger than this are refused before they are read.</summary>
  private const long _LARGEST = int.MaxValue - 64;

  public static VtkImageFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("VTK file not found.", file.FullName);
    if (file.Length > _LARGEST)
      throw new InvalidDataException("The file is larger than this reader holds.");

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static VtkImageFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var copy = new MemoryStream();
    stream.CopyTo(copy);
    return FromSpan(copy.GetBuffer().AsSpan(0, (int)copy.Length));
  }

  public static VtkImageFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static VtkImageFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.StartsWith(VtkLegacyReader.Magic))
      return VtkLegacyReader.Read(data);
    if (VtkImageFile.MatchesSignature(data) != null)
      return VtkXmlReader.Read(data);

    throw new InvalidDataException("This is no VTK file: neither \"# vtk DataFile Version\" nor a VTKFile element starts it.");
  }
}

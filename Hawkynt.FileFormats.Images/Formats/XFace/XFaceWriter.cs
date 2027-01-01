using System;
using System.IO;

namespace FileFormat.XFace;

/// <summary>Writes X-Faces in the lines of <c>compface</c>, ready to stand in the header of a mail.</summary>
public static class XFaceWriter {

  /// <summary>Digits in a line, and what the name of the field takes from the first.</summary>
  private const int _LINE_LENGTH = 78;

  /// <summary>Writes a file.</summary>
  public static byte[] ToBytes(XFaceFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Faces.Count == 0)
      throw new ArgumentException("There is no face to write.", nameof(file));

    using var output = new MemoryStream();
    foreach (var face in file.Faces) {
      // Only the name tells where the next face starts.
      if (file.HasFieldName || file.Faces.Count > 1)
        output.Write(XFaceReader.FieldName);

      ReadOnlySpan<byte> digits = XFaceCodec.Encode(face);
      for (var room = _LINE_LENGTH - XFaceReader.FieldName.Length; !digits.IsEmpty; room = _LINE_LENGTH) {
        var line = digits[..Math.Min(room, digits.Length)];
        output.WriteByte((byte)' ');
        output.Write(line);
        output.WriteByte((byte)'\n');
        digits = digits[line.Length..];
      }
    }

    return output.ToArray();
  }
}

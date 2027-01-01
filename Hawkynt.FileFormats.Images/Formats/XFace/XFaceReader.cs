using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.XFace;

/// <summary>Reads X-Faces: the digits alone, or header fields with their name.</summary>
public static class XFaceReader {

  /// <summary>More fields than any message has; what a file may hold is bounded by it.</summary>
  private const int _MAX_FACES = 4096;

  internal static ReadOnlySpan<byte> FieldName => "X-Face:"u8;

  /// <summary>Reads a file.</summary>
  public static XFaceFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Reads a stream to its end.</summary>
  public static XFaceFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    return FromBytes(buffer.ToArray());
  }

  /// <summary>Reads the bytes of a file.</summary>
  public static XFaceFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads the bytes of a file.</summary>
  public static XFaceFile FromSpan(ReadOnlySpan<byte> data) => new() {
    Faces = [.. ReadFields(data).Select(static digits => XFaceCodec.Decode(digits))],
    HasFieldName = _StartsWithName(data),
  };

  internal static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (_StartsWithName(header))
      return true;

    try {
      ReadFields(header);
      return null;
    } catch (InvalidDataException) {
      return false;
    }
  }

  /// <summary>The digits of every face, without blanks and line ends.</summary>
  /// <exception cref="InvalidDataException">The bytes are no text, or a face has no digits or too many.</exception>
  internal static List<byte[]> ReadFields(ReadOnlySpan<byte> data) {
    // FFmpeg ends its files with a zero byte.
    data = data.TrimEnd((byte)0);

    var result = new List<byte[]>();
    var digits = new byte[XFaceCodec.MaxDigits];
    var count = 0;
    var isFirstLine = true;
    while (!data.IsEmpty) {
      var end = data.IndexOf((byte)'\n');
      var line = end < 0 ? data : data[..end];
      data = end < 0 ? [] : data[(end + 1)..];

      if (_StartsWithName(line)) {
        if (!isFirstLine)
          Finish(result);

        line = line[FieldName.Length..];
      }

      isFirstLine = false;
      foreach (var character in line)
        switch (character) {
          case (byte)' ' or (byte)'\t' or (byte)'\r':
            break;
          case < XFaceCodec.FirstDigit or > XFaceCodec.LastDigit:
            throw new InvalidDataException($"The byte 0x{character:X2} has no place in an X-Face.");
          default:
            if (count == digits.Length)
              throw new InvalidDataException($"An X-Face has {XFaceCodec.MaxDigits} digits at most.");

            digits[count++] = character;
            break;
        }
    }

    Finish(result);
    return result;

    void Finish(List<byte[]> fields) {
      if (count == 0)
        throw new InvalidDataException("An X-Face without digits.");
      if (fields.Count == _MAX_FACES)
        throw new InvalidDataException($"More than {_MAX_FACES} X-Faces in one file.");

      fields.Add(digits[..count]);
      count = 0;
    }
  }

  /// <summary>Names of header fields may be written in capitals or small letters.</summary>
  private static bool _StartsWithName(ReadOnlySpan<byte> line)
    => line.Length >= FieldName.Length && Ascii.EqualsIgnoreCase(line[..FieldName.Length], FieldName);
}

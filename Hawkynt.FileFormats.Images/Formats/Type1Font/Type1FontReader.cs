using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Pdf.Fonts;

namespace FileFormat.Type1Font;

/// <summary>Takes a Type 1 font apart into its three parts, whichever way they are stored.</summary>
public static class Type1FontReader {

  /// <summary>How many zeros stand between the encrypted part and <c>cleartomark</c>.</summary>
  private const int _Zeros = 512;

  private const byte _Marker = 0x80;

  private enum _Segment : byte { Text = 1, Binary = 2, End = 3 }

  public static Type1FontFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Type 1 font not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static Type1FontFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static Type1FontFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static Type1FontFile FromSpan(ReadOnlySpan<byte> data) {
    var (container, clearText, plain, trailer) = _Parts(data);
    return Type1FontFile.FromParts(container, clearText, plain[..Type1Cipher.Lead], plain[Type1Cipher.Lead..], trailer);
  }

  /// <summary>How many glyphs a font has, none of which is run.</summary>
  internal static int CountGlyphs(ReadOnlySpan<byte> data) {
    var (_, clearText, plain, _) = _Parts(data);
    var program = Type1FontProgram.ParseStrict(clearText, plain[Type1Cipher.Lead..]);
    return program.GlyphCount - (program.HasNotdef ? 0 : 1);
  }

  /// <summary>Whether a file opens as a Type 1 font does, inside a .pfb segment or without one.</summary>
  internal static bool IsFont(ReadOnlySpan<byte> header) {
    if (header.Length > 6 && header[0] == _Marker && header[1] == (byte)_Segment.Text)
      header = header[6..];
    return header.StartsWith("%!PS-AdobeFont"u8) || header.StartsWith("%!FontType1"u8);
  }

  private static (Type1Container Container, byte[] ClearText, byte[] Plain, byte[] Trailer) _Parts(ReadOnlySpan<byte> data) {
    byte[] clearText, trailer;
    ReadOnlySpan<byte> cipher;
    Type1Container container;
    if (data.Length > 6 && data[0] == _Marker) {
      container = Type1Container.Pfb;
      (clearText, var binary, trailer) = _Segments(data);
      if (binary.Length == 0)
        (clearText, cipher, trailer) = _Program(clearText);
      else
        cipher = binary;
    } else {
      (clearText, cipher, trailer) = _Program(data);
      container = _IsHex(cipher) ? Type1Container.Pfa : Type1Container.Raw;
    }

    if (!clearText.AsSpan().StartsWith("%!"u8))
      throw new InvalidDataException("A Type 1 font begins \"%!\", and this file does not.");

    var bytes = _IsHex(cipher) ? _FromHex(cipher) : cipher.ToArray();
    if (bytes.Length <= Type1Cipher.Lead)
      throw new InvalidDataException("A Type 1 font has nothing behind eexec.");

    return (container, clearText, Type1Cipher.Decrypt(bytes, Type1Cipher.Eexec), trailer);
  }

  /// <summary>Joins the segments of a .pfb file: text before the encrypted part, that part, and text after it.</summary>
  private static (byte[] ClearText, byte[] Binary, byte[] Trailer) _Segments(ReadOnlySpan<byte> data) {
    List<byte> clearText = [], binary = [], trailer = [];
    while (!data.IsEmpty) {
      if (data[0] != _Marker || data.Length < 2)
        throw new InvalidDataException("A segment of this .pfb file does not begin with 0x80.");
      if (data[1] == (byte)_Segment.End)
        break;
      if (data[1] is not ((byte)_Segment.Text or (byte)_Segment.Binary))
        throw new InvalidDataException($"A .pfb file has no segments of type {data[1]}.");
      if (data.Length < 6)
        throw new InvalidDataException("This .pfb file ends inside the head of a segment.");

      var length = BinaryPrimitives.ReadUInt32LittleEndian(data[2..]);
      if (length > data.Length - 6)
        throw new InvalidDataException($"A segment of {length} bytes begins {data.Length - 6} bytes before the end of this .pfb file.");

      var isBinary = data[1] == (byte)_Segment.Binary;
      if (isBinary && trailer.Count > 0)
        throw new InvalidDataException("This .pfb file has a second encrypted part, which a Type 1 font has not.");

      var target = isBinary ? binary : binary.Count > 0 ? trailer : clearText;
      target.AddRange(data.Slice(6, (int)length).ToArray());
      data = data[(6 + (int)length)..];
    }

    return (clearText.ToArray(), binary.ToArray(), trailer.ToArray());
  }

  /// <summary>Finds the parts of a program that no segments mark.</summary>
  private static (byte[] ClearText, byte[] Cipher, byte[] Trailer) _Program(ReadOnlySpan<byte> data) {
    var start = _AfterEexec(data);
    var rest = data[start..];
    var end = rest.LastIndexOf("cleartomark"u8);
    if (end < 0)
      return (data[..start].ToArray(), rest.ToArray(), []);

    // The encrypted part may end in a byte that is a zero or white space as well, so no more than the 512 zeros go.
    var zeros = 0;
    var first = end;
    for (var at = end - 1; at >= 0 && zeros < _Zeros; --at)
      if (rest[at] == '0') {
        ++zeros;
        first = at;
      } else if (!_IsWhitespace(rest[at]))
        break;

    return (data[..start].ToArray(), rest[..first].ToArray(), rest[first..].ToArray());
  }

  /// <summary>Where the encrypted part begins: behind <c>currentfile eexec</c> and the white space after it.</summary>
  private static int _AfterEexec(ReadOnlySpan<byte> data) {
    for (var from = 0; data[from..].IndexOf("eexec"u8) is var found and >= 0;) {
      var at = from + found;
      from = at + 5;
      var before = data[..at].TrimEnd(" \t\r\n"u8);
      if (before.Length == at || !before.EndsWith("currentfile"u8) || from >= data.Length || !_IsWhitespace(data[from]))
        continue;

      while (from < data.Length && _IsWhitespace(data[from]))
        ++from;
      return from;
    }

    throw new InvalidDataException("A Type 1 font has an encrypted part behind \"currentfile eexec\", and this file has none.");
  }

  /// <summary>Whether the encrypted part is written in digits, which its first four bytes tell by the rules of the format.</summary>
  private static bool _IsHex(ReadOnlySpan<byte> cipher)
    => cipher.Length >= 4 && char.IsAsciiHexDigit((char)cipher[0]) && char.IsAsciiHexDigit((char)cipher[1])
      && char.IsAsciiHexDigit((char)cipher[2]) && char.IsAsciiHexDigit((char)cipher[3]);

  private static byte[] _FromHex(ReadOnlySpan<byte> digits) {
    var bytes = new List<byte>(digits.Length / 2);
    var high = -1;
    foreach (var digit in digits) {
      // There are files with a vertical tab or a zero byte between the digits.
      if (digit <= ' ')
        continue;
      if (!char.IsAsciiHexDigit((char)digit))
        throw new InvalidDataException($"The encrypted part of a .pfa file is written in hexadecimal digits, and 0x{digit:X2} is none.");

      var value = digit <= '9' ? digit - '0' : (digit | 0x20) - 'a' + 10;
      if (high < 0)
        high = value;
      else {
        bytes.Add((byte)((high << 4) | value));
        high = -1;
      }
    }

    // PostScript takes a last single digit as if a zero followed.
    if (high >= 0)
      bytes.Add((byte)(high << 4));
    return bytes.ToArray();
  }

  private static bool _IsWhitespace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
}

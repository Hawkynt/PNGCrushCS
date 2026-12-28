using System;
using System.Text;

namespace FileFormat.Type1Font;

/// <summary>Takes single entries out of the clear text of a Type 1 font.</summary>
internal static class Type1Text {

  /// <summary>The name an entry is defined as, <c>/FontName /Symbol def</c>; null where there is none.</summary>
  public static string? NameOf(ReadOnlySpan<byte> text, string key) {
    for (var value = _After(text, key); !value.IsEmpty; value = _After(value, key)) {
      if (value[0] != '/')
        continue;

      var length = 1;
      while (length < value.Length && value[length] is > (byte)' ' and not ((byte)'/' or (byte)'(' or (byte)')' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'<' or (byte)'>' or (byte)'%'))
        ++length;
      return length == 1 ? null : Encoding.Latin1.GetString(value[1..length]);
    }

    return null;
  }

  /// <summary>The string an entry is defined as, <c>/FamilyName (Symbol) def</c>, its escapes undone; null where there is none.</summary>
  public static string? StringOf(ReadOnlySpan<byte> text, string key) {
    var value = _After(text, key);
    if (value.IsEmpty || value[0] != '(')
      return null;

    var result = new StringBuilder();
    var depth = 1;
    for (var i = 1; i < value.Length; ++i) {
      var c = (char)value[i];
      switch (c) {
        case '(':
          ++depth;
          break;
        case ')' when --depth == 0:
          return result.ToString();
        case '\\' when i + 1 < value.Length: {
          c = (char)value[++i];
          if (c is >= '0' and <= '7') {
            var code = c - '0';
            for (var digits = 1; digits < 3 && i + 1 < value.Length && value[i + 1] is >= (byte)'0' and <= (byte)'7'; ++digits)
              code = code * 8 + value[++i] - '0';
            c = (char)(byte)code;
          } else
            c = c switch { 'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', 'f' => '\f', _ => c };
          break;
        }
      }

      result.Append(c);
    }

    return null;
  }

  /// <summary>What follows an entry's key and the white space behind it; empty where the key does not occur.</summary>
  private static ReadOnlySpan<byte> _After(ReadOnlySpan<byte> text, string key) {
    var needle = Encoding.ASCII.GetBytes('/' + key);
    while (text.IndexOf(needle) is var at and >= 0) {
      text = text[(at + needle.Length)..];
      if (text.IsEmpty || text[0] is > (byte)' ' and not ((byte)'/' or (byte)'('))
        continue;

      return text.TrimStart(" \t\r\n"u8);
    }

    return [];
  }
}

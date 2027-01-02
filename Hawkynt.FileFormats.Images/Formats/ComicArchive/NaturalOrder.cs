using System;
using System.Collections.Generic;

namespace FileFormat.ComicArchive;

/// <summary>Orders names as people do: page 2 comes before page 10, and large and small letters are the same.</summary>
internal sealed class NaturalOrder : IComparer<string> {

  public static NaturalOrder Instance { get; } = new();

  public int Compare(string? x, string? y) {
    ReadOnlySpan<char> first = x, second = y;
    while (!first.IsEmpty && !second.IsEmpty) {
      int order;
      if (char.IsAsciiDigit(first[0]) && char.IsAsciiDigit(second[0])) {
        var one = _Digits(ref first);
        var other = _Digits(ref second);
        order = one.Length != other.Length ? one.Length - other.Length : one.SequenceCompareTo(other);
      } else {
        order = _Rank(first[0]) - _Rank(second[0]);
        first = first[1..];
        second = second[1..];
      }

      if (order != 0)
        return order;
    }

    // Names that differ in zeros before a number or in the size of letters only.
    return first.Length != second.Length ? first.Length - second.Length : string.CompareOrdinal(x, y);
  }

  /// <summary>Takes a number off the front and returns it without the zeros before it.</summary>
  private static ReadOnlySpan<char> _Digits(ref ReadOnlySpan<char> text) {
    var length = 1;
    while (length < text.Length && char.IsAsciiDigit(text[length]))
      ++length;
    var result = text[..length].TrimStart('0');
    text = text[length..];
    return result;
  }

  /// <summary>The end of a folder's name comes before any other character, so that the files of a folder stay together.</summary>
  private static int _Rank(char c) => c == '/' ? 0 : char.ToUpperInvariant(c);
}

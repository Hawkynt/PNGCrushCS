using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.FigletFont;

/// <summary>The first line of a font. See SPEC.md.</summary>
public sealed record FigletHeader {

  internal const int SignatureLength = 5;

  private const int _RequiredNumbers = 5;

  private FigletHeader(string line) => this.Line = line;

  /// <summary>The line as it stands in the file.</summary>
  public string Line { get; }

  /// <summary>The character that is drawn as a blank, but keeps letters apart when they are pushed together.</summary>
  public Rune HardBlank { get; private init; }

  /// <summary>Rows of every letter.</summary>
  public int Height { get; private init; }

  /// <summary>Rows above the base line.</summary>
  public int Baseline { get; private init; }

  /// <summary>The most characters a line of a letter has, as the file states it.</summary>
  public int MaxLength { get; private init; }

  /// <summary>How letters are put side by side, in the values of FIGlet before 2.2.</summary>
  public int OldLayout { get; private init; }

  /// <summary>How many lines of comment follow.</summary>
  public int CommentLines { get; private init; }

  /// <summary>Whether text runs from right to left.</summary>
  public bool IsRightToLeft { get; private init; }

  /// <summary>How letters are put side by side and lines below each other; null where it is not stated.</summary>
  public int? FullLayout { get; private init; }

  /// <summary>Whether a file starts as a font does.</summary>
  internal static bool IsSignature(ReadOnlySpan<byte> data) => data.StartsWith("flf2a"u8) || data.StartsWith("tlf2a"u8);

  /// <summary>Reads the line.</summary>
  public static FigletHeader Parse(string line) {
    ArgumentNullException.ThrowIfNull(line);
    if (line.Length <= SignatureLength || Rune.DecodeFromUtf16(line.AsSpan(SignatureLength), out var hardBlank, out var length) != System.Buffers.OperationStatus.Done)
      throw _Damaged("the first line names no hard blank");

    Span<int> numbers = stackalloc int[_RequiredNumbers + 2];
    var found = 0;
    foreach (var word in line[(SignatureLength + length)..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)) {
      if (found == numbers.Length || !int.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out numbers[found]))
        break;

      ++found;
    }

    if (found < _RequiredNumbers)
      throw _Damaged($"the first line has {found} numbers instead of {_RequiredNumbers} or more");
    if (numbers[0] < 1 || numbers[4] < 0)
      throw _Damaged($"letters of {numbers[0]} rows behind {numbers[4]} lines of comment");

    return new(line) {
      HardBlank = hardBlank,
      Height = numbers[0],
      Baseline = numbers[1],
      MaxLength = numbers[2],
      OldLayout = numbers[3],
      CommentLines = numbers[4],
      IsRightToLeft = found > _RequiredNumbers && numbers[5] == 1,
      FullLayout = found > _RequiredNumbers + 1 ? numbers[6] : null,
    };
  }

  private static InvalidDataException _Damaged(string what) => new($"{FigletFontFile.FormatName}: {what}.");
}

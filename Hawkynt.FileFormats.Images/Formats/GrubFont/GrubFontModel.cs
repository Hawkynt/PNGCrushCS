using System;
using FileFormat.BdfFont;

namespace FileFormat.GrubFont;

/// <summary>Which neighbours a letter is joined to, in scripts that write it differently then, such as Arabic.</summary>
[Flags]
public enum GrubFontJoining {

  /// <summary>None: the letter as it stands alone.</summary>
  None = 0,

  /// <summary>The one to its left, which follows it.</summary>
  Left = 1,

  /// <summary>The one to its right, which goes before it.</summary>
  Right = 2,
}

/// <summary>One glyph.</summary>
public sealed record GrubFontGlyph {

  /// <summary>Which character the glyph draws.</summary>
  public int CodePoint { get; init; }

  /// <summary>Which form of the character it is.</summary>
  public GrubFontJoining Joining { get; init; }

  /// <summary>The number the index keeps for the character: its code point, and the joining in the top two bits.</summary>
  internal uint Code => (uint)this.CodePoint | (uint)this.Joining << GrubFontReader.JoiningShift;

  /// <summary>How large the bitmap is and where it lies.</summary>
  public BdfFontBox Box { get; init; }

  /// <summary>How many pixels the glyph moves the pen to the right.</summary>
  public int AdvanceWidth { get; init; }

  /// <summary>The bitmap, top row first, each row starting on a fresh byte, leftmost pixel in the top bit.</summary>
  public byte[] Bitmap { get; init; } = [];
}

/// <summary>A section this format does not define.</summary>
/// <param name="Name">Its four letters.</param>
/// <param name="Data">What it holds.</param>
public readonly record struct GrubFontSection(string Name, byte[] Data);

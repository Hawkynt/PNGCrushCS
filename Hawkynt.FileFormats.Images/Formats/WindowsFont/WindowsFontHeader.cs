using System;
using System.Buffers.Binary;

namespace FileFormat.WindowsFont;

/// <summary>Where the fields of a font are, and whether bytes look like one.</summary>
internal static class WindowsFontHeader {
  public const int Size = 2;
  public const int Copyright = 6;
  public const int CopyrightLength = 60;
  public const int Type = 66;
  public const int Points = 68;
  public const int VerticalResolution = 70;
  public const int HorizontalResolution = 72;
  public const int Ascent = 74;
  public const int InternalLeading = 76;
  public const int ExternalLeading = 78;
  public const int Italic = 80;
  public const int Underline = 81;
  public const int StrikeOut = 82;
  public const int Weight = 83;
  public const int CharacterSet = 85;
  public const int PixelWidth = 86;
  public const int PixelHeight = 88;
  public const int PitchAndFamily = 90;
  public const int AverageWidth = 91;
  public const int MaximumWidth = 93;
  public const int FirstCharacter = 95;
  public const int LastCharacter = 96;
  public const int DefaultCharacter = 97;
  public const int BreakCharacter = 98;
  public const int WidthBytes = 99;
  public const int Device = 101;
  public const int Face = 105;
  public const int BitsPointer = 109;
  public const int BitsOffset = 113;
  public const int Flags = 118;
  public const int SpaceBefore = 122;
  public const int SpaceWithin = 124;
  public const int SpaceAfter = 126;

  /// <summary>Where version 1 ends, and the least any font has.</summary>
  public const int CommonLength = 117;

  /// <summary>The type bit of a vector font.</summary>
  public const ushort VectorType = 1;

  /// <summary>The type bit of a font whose bitmaps are at a fixed address in memory instead of in the file.</summary>
  public const ushort InMemoryType = 4;

  /// <summary>The flags of glyphs with spacing of their own or with colours, whose table has another layout.</summary>
  public const uint OtherGlyphFlags = 0x04 | 0x08 | 0x20 | 0x40 | 0x80;

  /// <summary>Beyond this height or width the strokes of a vector font take two bytes a coordinate.</summary>
  public const int LargestByteGrid = 128;

  /// <summary>More than any font has; TrueType files, which open like version 1, all read as larger.</summary>
  private const uint _ImplausibleSize = 1 << 24;

  /// <summary>Where the table of characters starts.</summary>
  public static int TableStart(ushort version) => version switch { 0x100 => CommonLength, 0x200 => 118, _ => 148 };

  /// <summary>Whether bytes open a font, or <c>null</c> where there are too few of them to say.</summary>
  public static bool? Matches(ReadOnlySpan<byte> data) {
    if (data.Length < Copyright)
      return data.Length > 1 && !_IsVersion(data) ? false : null;

    var size = BinaryPrimitives.ReadUInt32LittleEndian(data[Size..]);
    if (!_IsVersion(data) || size is <= CommonLength or >= _ImplausibleSize)
      return false;
    if (data.Length < CommonLength)
      return null;

    bool InFile(ReadOnlySpan<byte> bytes, int field) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[field..]) < size;
    return data[Italic] <= 1 && data[Underline] <= 1 && data[StrikeOut] <= 1
      && BinaryPrimitives.ReadUInt16LittleEndian(data[PixelHeight..]) != 0
      && data[FirstCharacter] <= data[LastCharacter]
      && InFile(data, Device) && InFile(data, Face) && InFile(data, BitsOffset)
      && BinaryPrimitives.ReadUInt32LittleEndian(data[BitsOffset..]) >= CommonLength;
  }

  private static bool _IsVersion(ReadOnlySpan<byte> data) => data[0] == 0 && data[1] is >= 1 and <= 3;
}

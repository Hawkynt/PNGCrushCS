using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.TextMode;

/// <summary>What stands behind the data of a text-mode picture about it: SAUCE, revision 00.5.</summary>
/// <remarks>Texts are in code page 437; the blanks and zeros that fill them are left out.</remarks>
public sealed record SauceRecord {

  /// <summary>The data type of binary text, whose file type is half the number of columns.</summary>
  public const byte BinaryTextDataType = 5;

  /// <summary>The data type of text with codes in it, whose first number is the columns.</summary>
  public const byte CharacterDataType = 1;

  /// <summary>The most columns a screen may have.</summary>
  internal const int MaxColumns = 4096;

  /// <summary>Columns of a screen nothing is said about.</summary>
  internal const int DefaultColumns = 80;

  private const int _RecordSize = 128;
  private const int _CommentLength = 64;
  private const byte _EndOfFile = 0x1A;

  private static ReadOnlySpan<byte> _Id => "SAUCE00"u8;
  private static ReadOnlySpan<byte> _CommentId => "COMNT"u8;

  /// <summary>Title of the picture.</summary>
  public string Title { get; init; } = "";

  /// <summary>Who made it.</summary>
  public string Author { get; init; } = "";

  /// <summary>The group or company it was made for.</summary>
  public string Group { get; init; } = "";

  /// <summary>The day it was made, as <c>YYYYMMDD</c>.</summary>
  public string Date { get; init; } = "";

  /// <summary>Length of the data before this record, as stated; often wrong.</summary>
  public uint FileSize { get; init; }

  /// <summary>What kind of data it is; 5 is binary text.</summary>
  public byte DataType { get; init; }

  /// <summary>Which of that kind; for binary text half the number of columns.</summary>
  public byte FileType { get; init; }

  /// <summary>First number that depends on the type, the columns of an ANSI file.</summary>
  public ushort TInfo1 { get; init; }

  /// <summary>Second number that depends on the type, the lines of an ANSI file.</summary>
  public ushort TInfo2 { get; init; }

  /// <summary>Third number that depends on the type.</summary>
  public ushort TInfo3 { get; init; }

  /// <summary>Fourth number that depends on the type.</summary>
  public ushort TInfo4 { get; init; }

  /// <summary>How it is to be shown.</summary>
  public SauceFlags Flags { get; init; }

  /// <summary>Name of the font, or empty.</summary>
  public string FontName { get; init; } = "";

  /// <summary>Lines of comment, at most 255 of 64 characters.</summary>
  public IReadOnlyList<string> Comments { get; init; } = [];

  /// <summary>Whether a cell has nine dots.</summary>
  internal bool HasNineDots => (this.Flags & (SauceFlags.EightDots | SauceFlags.NineDots)) == SauceFlags.NineDots;

  /// <summary>The columns a record states for text with codes in it, or 80.</summary>
  internal static int ColumnsOfText(SauceRecord? sauce, string format) => sauce switch {
    not { DataType: CharacterDataType, TInfo1: > 0 } => DefaultColumns,
    { TInfo1: > MaxColumns } => throw new InvalidDataException($"{format}: {sauce.TInfo1} columns are more than {MaxColumns}."),
    _ => sauce.TInfo1,
  };

  /// <summary>The font a record names. Old records may have anything in that field, so only names of its list count.</summary>
  /// <param name="sauce">The record, or null.</param>
  /// <param name="format">Name of the format, for messages.</param>
  /// <param name="vga">The font of 8×16, which is taken where none is named.</param>
  /// <param name="canSubstitute">Whether <paramref name="vga"/> stands in for a font that is not available, which is otherwise an error.</param>
  internal static BitmapFont FontOf(SauceRecord? sauce, string format, BitmapFont vga, bool canSubstitute = false) {
    var name = sauce?.FontName ?? "";
    var family = name.EndsWith(" 437", StringComparison.Ordinal) ? name[..^4] : name;
    return family switch {
      "IBM VGA" => vga,
      "IBM VGA50" or "IBM EGA43" => BitmapFontEmbedded.IbmCga8x8,
      "IBM EGA" => BitmapFontEmbedded.IbmEga8x14,
      _ when canSubstitute => vga,
      _ when family.StartsWith("IBM ", StringComparison.Ordinal) || family.StartsWith("Amiga ", StringComparison.Ordinal)
          || family.StartsWith("C64 ", StringComparison.Ordinal) || family.StartsWith("Atari ", StringComparison.Ordinal)
        => throw new InvalidDataException($"{format}: the font \"{name}\" is not available."),
      _ => vga,
    };
  }

  /// <summary>The name of the IBM font of that size.</summary>
  internal static string NameOf(BitmapFont? font) => font?.CellHeight switch { 8 => "IBM VGA50", 14 => "IBM EGA", _ => "IBM VGA" };

  /// <summary>The font for text with codes in it: a VGA has other shapes for cells of nine dots than for those of eight.</summary>
  internal static BitmapFont FontOfText(SauceRecord? sauce, string format, bool canSubstitute = false)
    => FontOf(sauce, format, sauce?.HasNineDots == true ? VgaTextFont.Text8x16 : BitmapFontEmbedded.IbmVga8x16, canSubstitute);

  /// <summary>Takes the record, its comments and nothing else off the end of a file.</summary>
  /// <param name="file">The whole file.</param>
  /// <param name="content">What stands before them, the end-of-file byte included.</param>
  internal static SauceRecord? Detach(ReadOnlySpan<byte> file, out ReadOnlySpan<byte> content) {
    content = file;
    if (file.Length < _RecordSize || !file[^_RecordSize..].StartsWith(_Id))
      return null;

    var record = file[^_RecordSize..];
    content = file[..^_RecordSize];

    var lines = new string[record[104]];
    var block = _CommentId.Length + lines.Length * _CommentLength;
    if (lines.Length > 0 && content.Length >= block && content[^block..].StartsWith(_CommentId)) {
      var text = content[^(block - _CommentId.Length)..];
      for (var i = 0; i < lines.Length; ++i)
        lines[i] = _Text(text.Slice(i * _CommentLength, _CommentLength));

      content = content[..^block];
    } else
      lines = [];

    return new() {
      Title = _Text(record.Slice(7, 35)),
      Author = _Text(record.Slice(42, 20)),
      Group = _Text(record.Slice(62, 20)),
      Date = _Text(record.Slice(82, 8)),
      FileSize = BinaryPrimitives.ReadUInt32LittleEndian(record[90..]),
      DataType = record[94],
      FileType = record[95],
      TInfo1 = BinaryPrimitives.ReadUInt16LittleEndian(record[96..]),
      TInfo2 = BinaryPrimitives.ReadUInt16LittleEndian(record[98..]),
      TInfo3 = BinaryPrimitives.ReadUInt16LittleEndian(record[100..]),
      TInfo4 = BinaryPrimitives.ReadUInt16LittleEndian(record[102..]),
      Flags = (SauceFlags)record[105],
      FontName = _Text(record.Slice(106, 22)),
      Comments = lines,
    };
  }

  /// <summary>The data without the end-of-file byte before the record.</summary>
  internal static ReadOnlySpan<byte> WithoutEndOfFile(ReadOnlySpan<byte> content)
    => content is [.. var before, _EndOfFile] ? before : content;

  /// <summary>Writes the end-of-file byte, the comments and the record behind data of a length.</summary>
  internal void Append(Stream target, long contentLength) {
    var comments = this.Comments.Take(byte.MaxValue).ToArray();
    target.WriteByte(_EndOfFile);
    if (comments.Length > 0) {
      target.Write(_CommentId);
      Span<byte> line = stackalloc byte[_CommentLength];
      foreach (var comment in comments) {
        _Put(line, comment, (byte)' ');
        target.Write(line);
      }
    }

    Span<byte> record = stackalloc byte[_RecordSize];
    _Id.CopyTo(record);
    _Put(record.Slice(7, 35), this.Title, (byte)' ');
    _Put(record.Slice(42, 20), this.Author, (byte)' ');
    _Put(record.Slice(62, 20), this.Group, (byte)' ');
    _Put(record.Slice(82, 8), this.Date, (byte)' ');
    BinaryPrimitives.WriteUInt32LittleEndian(record[90..], contentLength > uint.MaxValue ? 0 : (uint)contentLength);
    record[94] = this.DataType;
    record[95] = this.FileType;
    BinaryPrimitives.WriteUInt16LittleEndian(record[96..], this.TInfo1);
    BinaryPrimitives.WriteUInt16LittleEndian(record[98..], this.TInfo2);
    BinaryPrimitives.WriteUInt16LittleEndian(record[100..], this.TInfo3);
    BinaryPrimitives.WriteUInt16LittleEndian(record[102..], this.TInfo4);
    record[104] = (byte)comments.Length;
    record[105] = (byte)this.Flags;
    _Put(record.Slice(106, 22), this.FontName, 0);
    target.Write(record);
  }

  /// <summary>The texts as a picture carries them, or null if there is none.</summary>
  internal ImageMetadata? ToMetadata() {
    List<TextMetadataEntry> entries = [];
    void Add(string keyword, string text) {
      if (text.Length > 0)
        entries.Add(new(keyword, text));
    }

    Add("Title", this.Title);
    Add("Author", this.Author);
    Add("Group", this.Group);
    Add("Creation Time", this.Date);
    Add("Comment", string.Join('\n', this.Comments));
    return entries.Count == 0 ? null : new() { TextEntries = entries };
  }

  /// <summary>A record with the texts a picture carries, or null if it has none of them.</summary>
  internal static SauceRecord? FromMetadata(ImageMetadata? metadata) {
    string Find(string keyword) => metadata?.TextEntries.FirstOrDefault(e => e.Keyword.Equals(keyword, StringComparison.OrdinalIgnoreCase)).Text ?? "";

    var date = Find("Creation Time");
    var comment = Find("Comment").ReplaceLineEndings("\n");
    SauceRecord record = new() {
      Title = Find("Title"),
      Author = Find("Author"),
      Group = Find("Group"),
      Date = date.Length == 8 && date.All(char.IsAsciiDigit) ? date : "",
      Comments = comment.Length == 0 ? [] : [.. comment.Split('\n').SelectMany(_Lines).Take(byte.MaxValue)],
    };
    return record.Title.Length + record.Author.Length + record.Group.Length + record.Date.Length + record.Comments.Count == 0 ? null : record;
  }

  /// <summary>A line cut into pieces that fit into the lines of a comment block.</summary>
  private static IEnumerable<string> _Lines(string line)
    => line.Length == 0 ? [""] : line.Chunk(_CommentLength).Select(static part => new string(part));

  private static string _Text(ReadOnlySpan<byte> field) {
    var end = field.IndexOf((byte)0);
    return Cp437.GetString(end < 0 ? field : field[..end]).TrimEnd(' ');
  }

  private static void _Put(Span<byte> field, string text, byte filler) {
    field.Fill(filler);
    for (var i = 0; i < Math.Min(field.Length, text.Length); ++i) {
      var code = Cp437.FromUnicode(text[i]);
      field[i] = code == 0 ? (byte)'?' : code;
    }
  }
}

/// <summary>How a text-mode picture is to be shown, from its SAUCE record.</summary>
[Flags]
public enum SauceFlags : byte {

  /// <summary>Nothing is said.</summary>
  None = 0,

  /// <summary>The highest bit of an attribute is a bright ground, not blinking.</summary>
  NonBlink = 1 << 0,

  /// <summary>Cells of eight dots.</summary>
  EightDots = 1 << 1,

  /// <summary>Cells of nine dots.</summary>
  NineDots = 1 << 2,

  /// <summary>Made for a screen whose dots are higher than wide.</summary>
  TallDots = 1 << 3,

  /// <summary>Made for a screen with square dots.</summary>
  SquareDots = 1 << 4,
}

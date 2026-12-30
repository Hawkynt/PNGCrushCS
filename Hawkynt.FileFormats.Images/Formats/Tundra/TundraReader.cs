using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.TextMode;

namespace FileFormat.Tundra;

/// <summary>Reads text screens of TUNDRA Draw.</summary>
public static class TundraReader {

  internal const byte Move = 1;
  internal const byte SetLetter = 2;
  internal const byte SetGround = 4;

  /// <summary>Characters up to this one can only be drawn behind a command.</summary>
  internal const byte LastCommand = SetLetter | SetGround;

  private const int _ColorLength = 4;
  private const byte _EndOfFile = 0x1A;

  public static TundraFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("TUNDRA Draw file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static TundraFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static TundraFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static TundraFile FromSpan(ReadOnlySpan<byte> data) {
    if (!data.StartsWith(TundraFile.Signature))
      throw new InvalidDataException("TUNDRA Draw: the signature is missing.");

    var sauce = SauceRecord.Detach(data, out var content);
    if (sauce != null)
      content = sauce.FileSize >= TundraFile.Signature.Length && sauce.FileSize < content.Length && content[(int)sauce.FileSize] == _EndOfFile
        ? content[..(int)sauce.FileSize]
        : SauceRecord.WithoutEndOfFile(content);
    if (content.Length < TundraFile.Signature.Length)
      throw new InvalidDataException("TUNDRA Draw: the file ends in the signature.");

    var columns = SauceRecord.ColumnsOfText(sauce, TundraFile.Name);
    TextCanvas<TrueColorCell> canvas = new(columns, TextScreenPainter.MaxTrueColorCells, TundraFile.Name);
    CellColor letter = default, ground = default;
    var rest = content[TundraFile.Signature.Length..];
    while (rest.Length > 0) {
      var command = _Take(ref rest, 1)[0];
      switch (command) {
        case Move:
          var place = _Take(ref rest, 2 * sizeof(uint));
          canvas.MoveTo(BinaryPrimitives.ReadUInt32BigEndian(place), BinaryPrimitives.ReadUInt32BigEndian(place[sizeof(uint)..]));
          break;
        case SetLetter or SetGround or (SetLetter | SetGround):
          var character = _Take(ref rest, 1)[0];
          if ((command & SetLetter) != 0)
            letter = _TakeColor(ref rest);
          if ((command & SetGround) != 0)
            ground = _TakeColor(ref rest);

          canvas.Put(new(character, letter, ground));
          break;
        case < LastCommand and not 0:
          throw new InvalidDataException($"TUNDRA Draw: nobody knows what command {command} is.");
        default:
          canvas.Put(new(command, letter, ground));
          break;
      }
    }

    return new() { ColumnCount = columns, Cells = canvas.ToCells(default), Sauce = sauce };
  }

  private static CellColor _TakeColor(ref ReadOnlySpan<byte> rest) {
    var color = _Take(ref rest, _ColorLength);
    return new(color[1], color[2], color[3]);
  }

  private static ReadOnlySpan<byte> _Take(ref ReadOnlySpan<byte> rest, int count) {
    if (rest.Length < count)
      throw new InvalidDataException("TUNDRA Draw: the file ends within a command.");

    var taken = rest[..count];
    rest = rest[count..];
    return taken;
  }
}

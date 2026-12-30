using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Isis3;

/// <summary>Writes ISIS3 cubes: a label with its samples behind it, or a label and the file it puts them in.</summary>
public static class Isis3Writer {

  /// <summary>How much room ISIS leaves for a label, so that it can grow without the samples being moved.</summary>
  private const int _LABEL_ROOM = 65536;

  /// <summary>The bytes of the main file: the whole cube, or its label where the samples are in a file of their own.</summary>
  public static byte[] ToBytes(Isis3File file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Content[..];
  }

  /// <summary>Writes the file with the samples beside a label that has none itself, under the name the label gives it.</summary>
  public static void WriteCompanions(Isis3File file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    if (file.DataFile == null)
      return;

    var name = file.DataFileName!;
    if (!Isis3Reader.IsPlainName(name) || name.Equals(target.Name, StringComparison.OrdinalIgnoreCase))
      throw new InvalidDataException($"The ISIS cube label puts the samples in {name}, which cannot be written beside {target.Name}.");

    File.WriteAllBytes(Path.Combine(target.DirectoryName!, name), file.DataFile);
  }

  /// <summary>Writes the text of a label.</summary>
  /// <param name="layout">How the samples lie, starting from 0 where they are in a file of their own.</param>
  /// <param name="type">What the samples are.</param>
  /// <param name="offset">What is added to every sample to get the value it stands for.</param>
  /// <param name="multiplier">What every sample is multiplied by before that.</param>
  /// <param name="isTiled">Whether the samples lie in tiles.</param>
  /// <param name="dataFileName">The file with the samples, or <c>null</c> where they follow the label.</param>
  /// <param name="groups">The text of further groups.</param>
  /// <returns>The label, and with it the room up to the samples where they follow.</returns>
  internal static byte[] Label(Isis3Layout layout, Isis3PixelType type, double offset, double multiplier, bool isTiled, string? dataFileName, IEnumerable<string> groups) {
    for (var room = _LABEL_ROOM; ; room = checked(room + _LABEL_ROOM)) {
      var text = new StringBuilder("Object = IsisCube\n  Object = Core\n");
      text.Append(CultureInfo.InvariantCulture, $"    StartByte   = {(dataFileName == null ? room + 1 : 1)}\n");
      if (dataFileName != null) {
        var quote = dataFileName.Contains('"') ? '\'' : '"';
        text.Append($"    ^Core       = {quote}{Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(dataFileName))}{quote}\n");
      }

      text.Append($"    Format      = {(isTiled ? "Tile" : "BandSequential")}\n");
      if (isTiled)
        text.Append(CultureInfo.InvariantCulture, $"    TileSamples = {layout.TileSamples}\n    TileLines   = {layout.TileLines}\n");

      text.Append($"""

            Group = Dimensions
              Samples = {layout.Samples}
              Lines   = {layout.Lines}
              Bands   = {layout.Bands}
            End_Group

            Group = Pixels
              Type       = {type}
              ByteOrder  = Lsb
              Base       = {_Number(offset)}
              Multiplier = {_Number(multiplier)}
            End_Group
          End_Object

        """.ReplaceLineEndings("\n"));
      foreach (var group in groups)
        text.Append($"\n  {group}\n");

      text.Append(CultureInfo.InvariantCulture, $"End_Object\n\nObject = Label\n  Bytes = {(dataFileName == null ? room : _LABEL_ROOM)}\nEnd_Object\nEnd\n");
      var bytes = Encoding.Latin1.GetBytes(text.ToString());
      if (dataFileName != null)
        return bytes;
      if (bytes.Length > room)
        continue;

      Array.Resize(ref bytes, room);
      return bytes;
    }
  }

  private static string _Number(double value) {
    var text = value.ToString("R", CultureInfo.InvariantCulture);
    return double.IsInteger(value) && !text.Contains('E') ? text + ".0" : text;
  }
}

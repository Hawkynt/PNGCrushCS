using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Hips;

/// <summary>Writes HIPS-1 and HIPS-2 image sequences.</summary>
/// <remarks>
/// HIPS-1 puts every field on a line of its own, which is the form <c>hipstopgm</c> needs. HIPS-2 follows the layout
/// of Landy's <c>wt_hips2_hdr</c> as SPEC.md describes it: the line before the binary area is padded with leading
/// blanks so that the header up to the binary area is a multiple of four bytes.
/// </remarks>
public static class HipsWriter {

  public static byte[] ToBytes(HipsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width < 1 || file.Height < 1 || file.FrameCount < 1)
      throw new ArgumentException("A HIPS sequence needs at least one frame of at least one pixel.", nameof(file));

    if (!Enum.IsDefined(file.PixelFormat))
      throw new ArgumentException($"HIPS pixel format {(int)file.PixelFormat} cannot be written.", nameof(file));

    var expected = HipsFile.FrameBytes(file.PixelFormat, file.Width, file.Height) * file.FrameCount;
    if (file.Data.Length != expected)
      throw new ArgumentException($"{file.FrameCount} frame(s) of {file.Width}x{file.Height} {file.PixelFormat} are {expected} bytes, not {file.Data.Length}.", nameof(file));

    foreach (var text in new[] { file.OriginalName, file.SequenceName, file.OriginalDate })
      if (text.Contains('\n'))
        throw new ArgumentException("HIPS names and dates are single lines.", nameof(file));

    var isHips2 = file.IsHips2 || file.PixelFormat > HipsPixelFormat.Complex && file.PixelFormat is not (HipsPixelFormat.PackedMsbFirst or HipsPixelFormat.PackedLsbFirst);
    var header = isHips2 ? _Hips2(file) : _Hips1(file);
    var result = new byte[header.Length + file.Data.Length + file.TrailingData.Length];
    header.CopyTo(result, 0);
    file.Data.CopyTo(result, header.Length);
    file.TrailingData.CopyTo(result, header.Length + file.Data.Length);
    return result;
  }

  private static byte[] _Hips1(HipsFile file) {
    var (code, packing) = file.PixelFormat switch {
      HipsPixelFormat.PackedMsbFirst => (0, 1),
      HipsPixelFormat.PackedLsbFirst => (0, 2),
      _ => ((int)file.PixelFormat, 0),
    };
    var bits = file.PixelFormat switch {
      HipsPixelFormat.PackedMsbFirst or HipsPixelFormat.PackedLsbFirst => 1,
      HipsPixelFormat.Short => 16,
      HipsPixelFormat.Int or HipsPixelFormat.Float => 32,
      HipsPixelFormat.Complex => 64,
      _ => file.BitsPerPixel is >= 1 and <= 8 ? file.BitsPerPixel : 8,
    };

    // The history is one line; more lines must be carried on with "|\" or they would be read as the description.
    var history = file.History.Length == 0 ? "\n" : file.History.EndsWith('\n') ? file.History : file.History + "\n";
    var lines = history[..^1].Split('\n');
    for (var i = 0; i < lines.Length - 1; ++i)
      if (!lines[i].EndsWith("|\\", StringComparison.Ordinal))
        throw new ArgumentException("A HIPS-1 history is one line, continued only with \"|\\\".", nameof(file));

    if (lines[^1].EndsWith("|\\", StringComparison.Ordinal))
      throw new ArgumentException("A HIPS-1 history cannot end in \"|\\\".", nameof(file));

    var description = file.Description.Length == 0 || file.Description.EndsWith('\n') ? file.Description : file.Description + "\n";
    if (("\n" + description).Contains("\n.\n", StringComparison.Ordinal))
      throw new ArgumentException("A HIPS-1 description cannot hold a line \".\", which ends the header.", nameof(file));

    var text = new StringBuilder()
      .Append(file.OriginalName).Append('\n')
      .Append(file.SequenceName).Append('\n')
      .Append(_N(file.FrameCount)).Append('\n')
      .Append(file.OriginalDate).Append('\n')
      .Append(_N(file.Height)).Append('\n')
      .Append(_N(file.Width)).Append('\n')
      .Append(_N(bits)).Append('\n')
      .Append(_N(packing)).Append('\n')
      .Append(_N(code)).Append('\n')
      .Append(history)
      .Append(description)
      .Append(".\n");
    return _Latin1(text.ToString());
  }

  private static byte[] _Hips2(HipsFile file) {
    var region = file.Region is (0, 0, 0, 0) ? (file.Height, file.Width, 0, 0) : file.Region;
    using var stream = new MemoryStream();
    void Line(string text) => stream.Write(_Latin1(text + "\n"));

    Line("HIPS");
    Line(file.OriginalName);
    Line(file.SequenceName);
    Line(_N(file.FrameCount));
    Line(file.OriginalDate);
    foreach (var number in new[] { file.Height, file.Width, region.Item1, region.Item2, region.Item3, region.Item4, (int)file.PixelFormat, Math.Max(1, file.ColorCount) })
      Line(_N(number));

    var history = _Latin1(file.History);
    Line(_N(history.Length));
    stream.Write(history);

    // As Landy's writer: a description that does not end in a line end gets one.
    var description = file.Description.Length == 0 || !file.Description.EndsWith('\n') ? file.Description + "\n" : file.Description;
    var descriptionBytes = _Latin1(description);
    Line(_N(descriptionBytes.Length));
    stream.Write(descriptionBytes);

    Line(_N(file.Parameters.Count));
    var offset = 0;
    foreach (var parameter in file.Parameters) {
      if (parameter.Name.Length == 0 || parameter.Name.Contains(' ') || parameter.Name.Contains('\n') || parameter.Type is not ('c' or 'b' or 's' or 'i' or 'f') || parameter.Count < 1)
        throw new ArgumentException($"HIPS-2 parameter \"{parameter.Name}\" cannot be written.", nameof(file));

      if (parameter.Count == 1) {
        if (parameter.Value.Length == 0 || parameter.Value.Contains(' ') || parameter.Value.Contains('\n'))
          throw new ArgumentException($"HIPS-2 parameter \"{parameter.Name}\" needs a value of one word.", nameof(file));

        Line($"{parameter.Name} {parameter.Type} 1 {parameter.Value}");
        continue;
      }

      if (parameter.Data.Length != parameter.Count * HipsParameter.SizeOf(parameter.Type))
        throw new ArgumentException($"HIPS-2 parameter \"{parameter.Name}\" has {parameter.Data.Length} bytes for {parameter.Count} values.", nameof(file));

      Line($"{parameter.Name} {parameter.Type} {_N(parameter.Count)} {_N(offset)}");
      offset += (parameter.Data.Length + 3) & ~3;
    }

    var size = _N(offset) + "\n";
    while ((stream.Length + size.Length) % 4 != 0)
      stream.WriteByte((byte)' ');

    stream.Write(_Latin1(size));
    foreach (var parameter in file.Parameters)
      if (parameter.Count > 1) {
        stream.Write(parameter.Data);
        for (var pad = parameter.Data.Length; pad % 4 != 0; ++pad)
          stream.WriteByte(0);
      }

    return stream.ToArray();
  }

  private static string _N(int value) => value.ToString(CultureInfo.InvariantCulture);

  private static byte[] _Latin1(string text) {
    foreach (var c in text)
      if (c > 0xFF)
        throw new ArgumentException("HIPS header text is 8-bit.");

    return Encoding.Latin1.GetBytes(text);
  }
}

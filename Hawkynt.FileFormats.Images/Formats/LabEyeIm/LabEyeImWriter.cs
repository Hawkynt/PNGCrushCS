using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.LabEyeIm;

/// <summary>Writes LabEye / IFUNC Image Memory files as Pillow writes them.</summary>
/// <remarks>
/// The header lines end in CR LF and are padded with NUL to offset 511, where the <c>0x1A</c> that ends the header
/// goes; then come the lookup table and the samples. A header too long for that is ended right after its last line,
/// as Pillow does.
/// </remarks>
public static class LabEyeImWriter {

  /// <summary>Where Pillow puts the byte that ends the header.</summary>
  private const int _HEADER_END = 511;

  public static byte[] ToBytes(LabEyeImFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width < 1 || file.Height < 1 || file.FrameCount < 1)
      throw new ArgumentException("An IM file needs at least one frame of at least one pixel.", nameof(file));

    var layout = LabEyeImLayout.Of(file.ImageType) ?? throw new ArgumentException($"IM image type \"{file.ImageType}\" cannot be written.", nameof(file));
    var expected = layout.FrameBytes(file.Width, file.Height) * file.FrameCount;
    if (file.Data.Length != expected)
      throw new ArgumentException($"{file.FrameCount} frame(s) of {file.Width}x{file.Height} \"{file.ImageType}\" are {expected} bytes, not {file.Data.Length}.", nameof(file));

    if (file.Lut is { Length: not LabEyeImFile.LutSize })
      throw new ArgumentException($"An IM lookup table is {LabEyeImFile.LutSize} bytes.", nameof(file));

    using var stream = new MemoryStream();
    foreach (var (key, value) in _Lines(file)) {
      if (key.Length == 0 || !char.IsAsciiLetter(key[0]) || key.Contains(':') || (key + value).Any(static c => c is '\r' or '\n' or '\0' or '\x1A' || c > 0xFF))
        throw new ArgumentException($"\"{key}: {value}\" cannot be an IM header line.", nameof(file));

      var line = Encoding.Latin1.GetBytes($"{key}: {value}\r\n");
      if (line.Length > LabEyeImFile.LongestLine)
        throw new ArgumentException($"IM header lines are at most {LabEyeImFile.LongestLine} bytes: \"{key}: {value}\".", nameof(file));

      stream.Write(line);
    }

    while (stream.Length < _HEADER_END)
      stream.WriteByte(0);

    stream.WriteByte(0x1A);
    if (file.Lut != null)
      stream.Write(file.Lut);

    stream.Write(file.Data);
    stream.Write(file.TrailingData);
    return stream.ToArray();
  }

  /// <summary>The file's own lines, with type, size, frame count and table brought in line with what is written.</summary>
  private static IEnumerable<(string Key, string Value)> _Lines(LabEyeImFile file) {
    var size = string.Create(CultureInfo.InvariantCulture, $"{file.Width}*{file.Height}");
    var frames = file.FrameCount.ToString(CultureInfo.InvariantCulture);
    var lines = file.HeaderLines.Select(static l => (l.Key, l.Value)).ToList();
    _Set(lines, LabEyeImFile.TypeKey, file.ImageType, 0, "Greyscale image");
    _Set(lines, LabEyeImFile.SizeKey, size, 1, "512*512");
    _Set(lines, LabEyeImFile.FramesKey, frames, 2, "1");
    if (file.Lut == null)
      lines.RemoveAll(static l => l.Key == LabEyeImFile.LutKey);
    else if (!lines.Exists(static l => l.Key == LabEyeImFile.LutKey))
      lines.Add((LabEyeImFile.LutKey, "1"));

    return lines;
  }

  /// <summary>Gives a key the value, where it stands or, new, at about the place Pillow puts it; a missing line that would say what a reader assumes anyway stays missing.</summary>
  private static void _Set(List<(string Key, string Value)> lines, string key, string value, int place, string assumed) {
    var at = lines.FindLastIndex(l => l.Key == key);
    if (at >= 0) {
      // A value that says the same in other words is left as it is, so that a file read is written back unchanged.
      if (key == LabEyeImFile.TypeKey ? lines[at].Value != value : !_SameNumbers(lines[at].Value, value))
        lines[at] = (key, value);

      return;
    }

    if (value != assumed)
      lines.Insert(Math.Min(place, lines.Count), (key, value));
  }

  private static bool _SameNumbers(string a, string b)
    => a.Replace('*', ',').Split(',').Select(static s => s.Trim()).SequenceEqual(b.Replace('*', ',').Split(','));
}

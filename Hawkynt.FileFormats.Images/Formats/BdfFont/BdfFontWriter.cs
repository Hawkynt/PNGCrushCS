using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.BdfFont;

/// <summary>Writes BDF fonts, with the lines in the order the X server insists on.</summary>
public static class BdfFontWriter {

  public static byte[] ToBytes(BdfFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.BitsPerPixel is not (1 or 2 or 4 or 8))
      throw new ArgumentException($"A BDF font has 1, 2, 4 or 8 bits to a pixel, not {file.BitsPerPixel}.", nameof(file));
    if (file.Glyphs is not { Count: > 0 })
      throw new ArgumentException("A BDF font needs at least one glyph.", nameof(file));

    using var output = new MemoryStream();
    using (var writer = new StreamWriter(output, Encoding.Latin1, leaveOpen: true) { NewLine = "\n" }) {
      _WriteHeader(writer, file);
      foreach (var glyph in file.Glyphs)
        _WriteGlyph(writer, glyph, file.BitsPerPixel);

      writer.WriteLine("ENDFONT");
    }

    return output.ToArray();
  }

  private static void _WriteHeader(StreamWriter writer, BdfFontFile file) {
    _WriteText(writer, "STARTFONT", file.Version);
    foreach (var comment in file.Comments)
      _WriteText(writer, "COMMENT", comment);

    _WriteText(writer, "FONT", file.FontName);
    var depth = file.BitsPerPixel == 1 ? "" : _Line($" {file.BitsPerPixel}");
    writer.WriteLine(_Line($"SIZE {file.PointSize} {file.ResolutionX} {file.ResolutionY}{depth}"));
    _WriteBox(writer, "FONTBOUNDINGBOX", file.BoundingBox);
    if (file.ContentVersion is { } contentVersion)
      writer.WriteLine(_Line($"CONTENTVERSION {contentVersion}"));
    if (file.MetricsSet is { } metricsSet)
      writer.WriteLine(_Line($"METRICSSET {metricsSet}"));

    _WriteHorizontal(writer, file.Metrics);
    _WriteVertical(writer, file.Metrics);
    if (file.Properties is { } properties) {
      writer.WriteLine(_Line($"STARTPROPERTIES {properties.Count}"));
      foreach (var (name, value, isQuoted) in properties)
        _WriteText(writer, _Checked(name), isQuoted ? $"\"{value.Replace("\"", "\"\"")}\"" : value);

      writer.WriteLine("ENDPROPERTIES");
    }

    writer.WriteLine(_Line($"CHARS {file.Glyphs.Count}"));
  }

  private static void _WriteGlyph(StreamWriter writer, BdfFontGlyph glyph, int bitsPerPixel) {
    var box = glyph.Box;
    if (box.Width < 0 || box.Height < 0)
      throw new ArgumentException($"Glyph '{glyph.Name}' cannot be {box.Width}x{box.Height}.");

    var stride = box.IsEmpty ? 0 : box.Stride(bitsPerPixel);
    if (glyph.Bitmap == null || glyph.Bitmap.Length != (long)stride * box.Height)
      throw new ArgumentException($"Glyph '{glyph.Name}' of {box.Width}x{box.Height} takes {(long)stride * box.Height} bytes, not {glyph.Bitmap?.Length ?? 0}.");

    _WriteText(writer, "STARTCHAR", glyph.Name);
    writer.WriteLine(glyph.AlternateEncoding is { } alternate
      ? _Line($"ENCODING {glyph.Encoding} {alternate}")
      : _Line($"ENCODING {glyph.Encoding}"));
    _WriteHorizontal(writer, glyph.Metrics);
    _WriteBox(writer, "BBX", box);
    _WriteVertical(writer, glyph.Metrics);
    if (glyph.Attributes is { } attributes)
      writer.WriteLine(_Line($"ATTRIBUTES {attributes:X4}"));

    writer.WriteLine("BITMAP");
    for (var offset = 0; offset < glyph.Bitmap.Length; offset += stride)
      writer.WriteLine(Convert.ToHexString(glyph.Bitmap, offset, stride));

    writer.WriteLine("ENDCHAR");
  }

  private static void _WriteHorizontal(StreamWriter writer, BdfFontMetrics metrics) {
    _WriteVector(writer, "SWIDTH", metrics.ScalableWidth);
    _WriteVector(writer, "DWIDTH", metrics.DeviceWidth);
  }

  private static void _WriteVertical(StreamWriter writer, BdfFontMetrics metrics) {
    _WriteVector(writer, "SWIDTH1", metrics.VerticalScalableWidth);
    _WriteVector(writer, "DWIDTH1", metrics.VerticalDeviceWidth);
    _WriteVector(writer, "VVECTOR", metrics.VerticalOrigin);
  }

  private static void _WriteVector(StreamWriter writer, string keyword, BdfFontVector? vector) {
    if (vector is { } value)
      writer.WriteLine(_Line($"{keyword} {value.X} {value.Y}"));
  }

  private static void _WriteBox(StreamWriter writer, string keyword, BdfFontBox box)
    => writer.WriteLine(_Line($"{keyword} {box.Width} {box.Height} {box.X} {box.Y}"));

  private static void _WriteText(StreamWriter writer, string keyword, string text)
    => writer.WriteLine(text.Length == 0 ? keyword : $"{keyword} {_Checked(text)}");

  private static string _Line(FormattableString line) => line.ToString(CultureInfo.InvariantCulture);

  /// <summary>Refuses text that would not be the same text when it is read again.</summary>
  private static string _Checked(string text) {
    foreach (var character in text)
      if (character is '\n' or '\r' or > '\u00FF')
        throw new ArgumentException($"BDF text is a line of Latin-1 and cannot hold U+{(int)character:X4}.");

    return text;
  }
}

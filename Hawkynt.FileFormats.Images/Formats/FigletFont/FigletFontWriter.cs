using System;
using System.Linq;
using System.Text;
using FileFormat.TextMode;

namespace FileFormat.FigletFont;

/// <summary>Writes fonts of FIGlet and TOIlet. See SPEC.md.</summary>
public static class FigletFontWriter {

  public static byte[] ToBytes(FigletFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var lines = file.Comments.Prepend(file.Header.Line).Concat(file.Letters.SelectMany(static l => l.Tag == null ? l.Lines : l.Lines.Prepend(l.Tag)));
    var text = string.Join(file.LineEnd, lines) + (file.IsLastLineEnded ? file.LineEnd : "");
    return file.Encoding switch {
      FigletEncoding.Latin1 => Encoding.Latin1.GetBytes(text),
      FigletEncoding.Cp437 => [.. text.Select(static c => c < 0x80 ? (byte)c : (byte)Array.LastIndexOf(Cp437.ToUnicode, c))],
      _ => Encoding.UTF8.GetBytes(text),
    };
  }
}

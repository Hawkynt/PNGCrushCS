using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using FileFormat.Core.Vector;
using FileFormat.Emf;
using FileFormat.Pdf.Fonts;

namespace FileFormat.Lottie;

/// <summary>The fonts an animation names and the outlines of letters it brings along.</summary>
/// <remarks>Without outlines the TrueType fonts in the file are used, and where there are none the bundled faces stand in. A font is never fetched from the address the file gives.</remarks>
internal sealed class LottieFonts {

  private readonly Dictionary<string, (string Family, string Style, string Weight, double Ascent)> _fonts = [];
  private readonly Dictionary<(string Letter, string Family, string Style), (double Width, List<LottiePath> Paths, bool IsDrawable)> _letters = [];
  private readonly EmfFaces _faces = new();
  private readonly Dictionary<string, string> _addresses = [];
  private readonly Dictionary<string, EmfFace?> _own = [];
  private readonly Dictionary<(string Font, int Code), bool> _drawable = [];
  private readonly Func<string, string, byte[]?> _files;

  public LottieFonts(JsonElement root, LottieContext context, Func<string, string, byte[]?> files) {
    this._files = files;
    foreach (var font in root.Member("fonts").Member("list").Items())
      if (font.Member("fName").Text() is { } name) {
        this._fonts[name] = (font.Member("fFamily").Text() ?? name, font.Member("fStyle").Text() ?? "", font.Member("fWeight").Text() ?? "", font.Member("ascent").Number(75));
        if (font.Member("fPath").Text() is { Length: > 0 } address)
          this._addresses[name] = address;
      }

    this.HasOutlines = root.Member("chars").ValueKind == JsonValueKind.Array && root.Member("chars").GetArrayLength() > 0;
    foreach (var letter in root.Member("chars").Items()) {
      var paths = new List<LottiePath>();
      _Collect(new LottieShapeReader(context, new List<string>()).Read(letter.Member("data").Member("shapes")), LottieMatrix.Identity, paths, 0);
      this._letters.TryAdd(
        (letter.Member("ch").Text() ?? "", letter.Member("fFamily").Text() ?? "", letter.Member("style").Text() ?? ""),
        (letter.Member("w").Number(0) / 100, paths, letter.Member("t").Integer() != 1)
      );
    }
  }

  /// <summary>Whether the animation brings outlines along; then what is not among them is not drawn.</summary>
  public bool HasOutlines { get; }

  /// <summary>Whether a letter has been asked for that only a bundled face could give.</summary>
  public bool HasStandIns { get; private set; }

  /// <summary>How high the letters of a font are above the line, as a share of their size.</summary>
  public double Ascent(string font) => this._fonts.TryGetValue(font, out var known) ? known.Ascent / 100 : 0.75;

  /// <summary>How wide a letter is, as a share of its size.</summary>
  public double Width(string font, string letter) {
    if (this.HasOutlines)
      return this._Letter(font, letter)?.Width ?? 0;

    var width = 0.0;
    foreach (var code in EmfFace.Codes(letter))
      width += this._Face(font, code).Advance(code);
    return width;
  }

  /// <summary>The outlines of a letter of a given size; null where there are none for it.</summary>
  public List<LottiePath>? Outline(string font, string letter, double size) {
    if (this.HasOutlines)
      return this._Letter(font, letter) is { IsDrawable: true } known ? known.Paths.ConvertAll(path => Transformed(path, Matrix2D.Scaling(size, size))) : null;

    var (place, path) = (0.0, new EmfPath());
    foreach (var code in EmfFace.Codes(letter)) {
      var face = this._Face(font, code);
      face.Draw(path, code, new(size, 0, 0, size, place * size, 0));
      place += face.Advance(code);
    }

    return _Figures(path);
  }

  private (double Width, List<LottiePath> Paths, bool IsDrawable)? _Letter(string font, string letter) {
    var (family, style) = this._fonts.TryGetValue(font, out var known) ? (known.Family, known.Style) : (font, "");
    return this._letters.TryGetValue((letter, family, style), out var found) ? found : null;
  }

  /// <summary>The font of the file if it has the character, or else the bundled face most like it.</summary>
  private EmfFace _Face(string font, int code) {
    if (!this._own.TryGetValue(font, out var own))
      this._own[font] = own = this._addresses.TryGetValue(font, out var address) && LottieAsset.Bytes("", address, this._files) is { } data ? _Read(data) : null;
    if (own != null) {
      if (!this._drawable.TryGetValue((font, code), out var isDrawable))
        this._drawable[(font, code)] = isDrawable = _CanDraw(own, code);
      if (isDrawable)
        return own;
    }

    this.HasStandIns = true;
    var (family, style, weight, _) = this._fonts.TryGetValue(font, out var known) ? known : (font, font, "", 0);
    var isBold = style.Contains("bold", StringComparison.OrdinalIgnoreCase) || style.Contains("black", StringComparison.OrdinalIgnoreCase) || style.Contains("heavy", StringComparison.OrdinalIgnoreCase)
                 || double.TryParse(weight, out var number) && number >= 600;
    var isItalic = style.Contains("italic", StringComparison.OrdinalIgnoreCase) || style.Contains("oblique", StringComparison.OrdinalIgnoreCase);
    return this._faces.Find(family, isBold, isItalic);
  }

  /// <summary>A TrueType font, or null where the bytes are none.</summary>
  private static EmfFace? _Read(byte[] data) {
    try {
      var program = TrueTypeFontProgram.Parse(data);
      return new(program, program, false, default);
    } catch (Exception failure) when (_IsDamage(failure)) {
      return null;
    }
  }

  /// <summary>Whether a font has a character of its own that is not damaged.</summary>
  private static bool _CanDraw(EmfFace face, int code) {
    try {
      if (!face.Knows(code))
        return false;

      face.Draw(new(), code, Matrix2D.Identity);
      return double.IsFinite(face.Advance(code));
    } catch (Exception failure) when (_IsDamage(failure)) {
      return false;
    }
  }

  private static bool _IsDamage(Exception failure) => failure is InvalidDataException or IndexOutOfRangeException or ArgumentException or OverflowException;

  /// <summary>Gathers the figures of a letter, whose groups do not move.</summary>
  private static void _Collect(List<LottieItem> items, LottieMatrix matrix, List<LottiePath> paths, int depth) {
    if (depth > 64)
      return;

    foreach (var item in items)
      if (item is LottieGroup group)
        _Collect(group.Items, group.Transform?.At(0).Then(matrix) ?? matrix, paths, depth + 1);
      else if (item is LottieShape shape && shape.At(0) is { } path)
        paths.Add(Transformed(path, matrix.Then(LottieMatrix.Scaling(0.01, 0.01)).Plane));
  }

  public static LottiePath Transformed(LottiePath path, Matrix2D transform) {
    return new(path.IsClosed, path.Vertices.ConvertAll(vertex => new LottieVertex(Place(vertex.At), Place(vertex.In), Place(vertex.Out))));

    LottiePoint Place(LottiePoint point) {
      var (x, y) = transform.Apply(point.X, point.Y);
      return new(x, y);
    }
  }

  private static List<LottiePath> _Figures(EmfPath path) {
    var (result, at) = (new List<LottiePath>(), 0);
    List<LottieVertex>? figure = null;
    foreach (var verb in path.Verbs)
      switch (verb) {
        case EmfPath.Verb.Move:
          result.Add(new(true, figure = [new(Next())]));
          break;
        case EmfPath.Verb.Line:
          figure!.Add(new(Next()));
          break;
        case EmfPath.Verb.Curve:
          figure![^1] = figure[^1] with { Out = Next() };
          var arriving = Next();
          var end = Next();
          figure.Add(new(end, arriving, end));
          break;
      }

    return result;

    LottiePoint Next() {
      var (x, y) = path.Points[at++];
      return new(x, y);
    }
  }
}

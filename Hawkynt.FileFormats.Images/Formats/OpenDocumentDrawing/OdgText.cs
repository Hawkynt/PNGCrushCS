using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Emf;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>How a run of characters looks. Lengths are hundredths of a millimetre.</summary>
internal sealed record OdgRunStyle {
  public required EmfFace Face { get; init; }

  /// <summary>The size lines are measured by.</summary>
  public double Size { get; init; }

  /// <summary>The size the characters are drawn at, smaller for raised and lowered ones.</summary>
  public double DrawnSize { get; init; }

  /// <summary>How far the characters are raised.</summary>
  public double Rise { get; init; }

  /// <summary>The colour, or null for one that stands out from the ground.</summary>
  public Rgba32? Colour { get; init; }

  public Rgba32? Highlight { get; init; }
  public double Spacing { get; init; }

  /// <summary>How wide characters are drawn compared to how they should be.</summary>
  public double Stretch { get; init; } = 1;

  /// <summary>How many lines lie under, through and over the characters.</summary>
  public (int Under, int Through, int Over) Lines { get; init; }

  public Rgba32? LineColour { get; init; }
  public bool IsOutlined { get; init; }
  public bool HasShadow { get; init; }

  /// <summary>Whether pairs such as A and V move closer together.</summary>
  public bool IsKerned { get; init; }

  /// <summary>What two neighbours come closer by.</summary>
  public double Kerning(int left, int right) => this.IsKerned ? this.Face.Kerning(left, right) * this.DrawnSize * this.Stretch : 0;

  public double Advance(int code) => this.Face.Advance(code) * this.DrawnSize * this.Stretch + this.Spacing;

  /// <summary>The same look at another size.</summary>
  public OdgRunStyle Scaled(double share, double spacing) => this with { Size = this.Size * share, DrawnSize = this.DrawnSize * share, Rise = this.Rise * share, Spacing = this.Spacing * spacing };
}

/// <summary>Characters of one look; a tabulator and a forced break are characters of their own.</summary>
internal sealed record OdgRun(int[] Codes, OdgRunStyle Style) {
  public const int Tabulator = '\t', Break = '\n';
}

/// <summary>What stands in front of a paragraph in a list.</summary>
/// <param name="Run">Its characters.</param>
/// <param name="Picture">Its picture, where it is one.</param>
/// <param name="Size">The picture's size.</param>
/// <param name="Width">The room kept for it.</param>
/// <param name="Align">Where in that room it stands.</param>
/// <param name="IsBullet">Whether it is a sign rather than a number.</param>
internal sealed record OdgLabel(OdgRun Run, RawImage? Picture, (double Width, double Height) Size, double Width, string Align, bool IsBullet = false);

/// <summary>One paragraph. Lengths are hundredths of a millimetre.</summary>
internal sealed record OdgParagraph(IReadOnlyList<OdgRun> Runs, OdgRunStyle EndStyle) {
  public string Align { get; init; } = "start";
  public bool IsRightToLeft { get; init; }
  public double Left { get; init; }
  public double Right { get; init; }
  public double Indent { get; init; }
  public double Above { get; init; }
  public double Below { get; init; }

  /// <summary>The distance of lines as a share of what the characters need.</summary>
  public double LineShare { get; init; } = 1;

  /// <summary>The height every line has, whatever stands in it; nought for one that fits.</summary>
  public double FixedLine { get; init; }

  public double LeastLine { get; init; }
  public double Leading { get; init; }

  /// <summary>Where tabulators stop, and on which side of the stop the text goes on.</summary>
  public IReadOnlyList<(double Position, string Type)> TabStops { get; init; } = [];

  public double TabDistance { get; init; } = 1250;
  public OdgLabel? Label { get; init; }
}

/// <summary>Gathers the paragraphs of a shape with everything their styles come to.</summary>
/// <param name="document">The drawing.</param>
/// <param name="styles">The styles of the part the shape stands in.</param>
/// <param name="faces">The faces.</param>
/// <param name="fields">What fields stand for whose text the file leaves open.</param>
internal sealed class OdgTextReader(OdgDocument document, OdgStyles styles, EmfFaces faces, IReadOnlyDictionary<string, string> fields) {

  private const int _MaximumCharacters = 1_000_000;

  private readonly List<OdgParagraph> _paragraphs = [];
  private readonly Dictionary<Dictionary<string, string>, OdgRunStyle> _looks = [];
  private int _characters;
  private OdgRunStyle? _empty;

  /// <summary>Reads the paragraphs below an element.</summary>
  public IReadOnlyList<OdgParagraph> Read(OdgNode element, OdgStyle shape) {
    this._Walk(element, shape, null, 0, []);
    return this._paragraphs;
  }

  private void _Walk(OdgNode element, OdgStyle shape, OdgNode? list, int level, List<int> counts) {
    var isFirst = true;
    foreach (var child in element.Children)
      switch (child.Name) {
        case "text:p" or "text:h":
          this._Add(child, shape, isFirst ? list : null, isFirst || list == null ? level : -level, counts);
          isFirst = false;
          break;
        case "text:list" or "text:ordered-list" or "text:unordered-list": {
          var style = styles.Find("text:list-style", child["text:style-name"]) ?? list ?? shape.List ?? styles.Find("text:list-style", shape.ListName);
          while (counts.Count <= level)
            counts.Add(0);
          counts.RemoveRange(level + 1, counts.Count - level - 1);
          if (child["text:continue-numbering"] != "true")
            counts[level] = 0;

          foreach (var item in child.Children)
            if (item.Name is "text:list-item" or "text:list-header") {
              if (item.Name == "text:list-item")
                counts[level] = OdgUnits.Number(item["text:start-value"]) is { } start ? (int)start - 1 : counts[level];
              this._Walk(item, shape, item.Name == "text:list-item" ? style ?? _NoList : null, level + 1, counts);
            }

          isFirst = false;
          break;
        }
        case "text:section" or "text:numbered-paragraph":
          this._Walk(child, shape, list, level, counts);
          break;
      }
  }

  private static readonly OdgNode _NoList = new("text:list-style");

  private void _Add(OdgNode element, OdgStyle shape, OdgNode? list, int level, List<int> counts) {
    var style = styles.Resolve("paragraph", element["text:style-name"]).Over(shape);
    var text = style.Text;
    var runs = new List<OdgRun>();
    var spaces = true;
    this._empty = null;
    this._Runs(element, text, runs, ref spaces);

    var properties = style.Paragraph;
    var size = OdgUnits.Length(text.GetValueOrDefault("fo:font-size")) ?? 18 * OdgUnits.PerPoint;
    var lineHeight = properties.GetValueOrDefault("fo:line-height");
    var (left, indent) = (Length("fo:margin-left"), properties.GetValueOrDefault("style:auto-text-indent") == "true" ? size : Length("fo:text-indent"));
    OdgLabel? label = null;
    if (level != 0 && (list ?? shape.List ?? styles.Find("text:list-style", shape.ListName)) is { } numbering && _Level(numbering, Math.Abs(level)) is { } look) {
      var place = look.Child("style:list-level-properties") ?? look.Child("style:properties");
      var alignment = place?.Child("style:list-level-label-alignment");
      var width = OdgUnits.Length(place?["text:min-label-width"], 0);
      if (alignment != null) {
        left = OdgUnits.Length(alignment["fo:margin-left"], left);
        indent = OdgUnits.Length(alignment["fo:text-indent"], indent);
        width = Math.Max(0, -indent);
      } else if (left == 0 && indent == 0)
        (left, indent) = (OdgUnits.Length(place?["text:space-before"], 0) + width, -width);
      else
        width = Math.Max(width, -indent);

      if (list != null && properties.GetValueOrDefault("text:enable-numbering") != "false") {
        ++counts[Math.Abs(level) - 1];
        label = this._Label(numbering, look, Math.Abs(level), counts, runs.Count > 0 ? runs[0].Style : this._Look(text), text, Math.Max(width, 0), place?["fo:text-align"] ?? "start");
      }
    }

    this._paragraphs.Add(new(runs, this._empty ?? this._Look(text)) {
      Align = properties.GetValueOrDefault("fo:text-align") ?? "start",
      IsRightToLeft = properties.GetValueOrDefault("style:writing-mode") is "rl-tb" or "rl",
      Left = left,
      Right = Length("fo:margin-right"),
      Indent = indent,
      Above = Length("fo:margin-top"),
      Below = Length("fo:margin-bottom"),
      LineShare = OdgUnits.Percent(lineHeight, 1) is > 0 and var share ? share : 1,
      FixedLine = Math.Max(0, OdgUnits.Length(lineHeight, 0)),
      LeastLine = Length("style:line-height-at-least"),
      Leading = Length("style:line-spacing"),
      TabStops = [.. (style.TabStops?.Children ?? []).Where(stop => stop.Name == "style:tab-stop").Select(stop => (OdgUnits.Length(stop["style:position"], 0), stop["style:type"] ?? "left")).OrderBy(stop => stop.Item1)],
      TabDistance = OdgUnits.Length(properties.GetValueOrDefault("style:tab-stop-distance")) is > 1 and var distance ? distance : 1250,
      Label = label
    });

    double Length(string name) {
      var value = properties.GetValueOrDefault(name) ?? (name.StartsWith("fo:margin-", StringComparison.Ordinal) ? properties.GetValueOrDefault("fo:margin") : null);
      return OdgUnits.Percent(value) is { } of ? of * size : OdgUnits.Length(value, 0);
    }
  }

  private static OdgNode? _Level(OdgNode list, int level) {
    OdgNode? last = null;
    foreach (var child in list.Children)
      if (child.Name.StartsWith("text:list-level-style-", StringComparison.Ordinal) && (int)(OdgUnits.Number(child["text:level"]) ?? 1) is var own && own <= level)
        last = child;

    return last;
  }

  /// <summary>How much wider a disc is in OpenSymbol than in Liberation Sans.</summary>
  private const double _SymbolSize = 0.795 / 0.604;

  private OdgLabel? _Label(OdgNode numbering, OdgNode look, int level, List<int> counts, OdgRunStyle first, Dictionary<string, string> text, double width, string align) {
    var properties = new Dictionary<string, string>(text, StringComparer.Ordinal);
    var own = look.Child("style:text-properties") ?? look.Child("style:properties");
    if (own != null)
      OdgStyle.LayText(own.Attributes, properties);

    var share = OdgUnits.Percent(look["text:bullet-relative-size"]) ?? OdgUnits.Percent(own?["fo:font-size"]) ?? 1;
    var style = this._Look(properties) with { Size = first.Size * share, DrawnSize = first.Size * share, Rise = 0, Spacing = 0, Highlight = null };
    if (style.Colour == null && own?["fo:color"] == null)
      style = style with { Colour = first.Colour };

    switch (look.Name) {
      case "text:list-level-style-bullet":
        // The font bullets are usually from draws round and square ones larger than the fonts at hand do.
        var font = own?["fo:font-family"] ?? own?["style:font-name"];
        if (look["text:bullet-char"] is "●" or "○" or "■" or "□" && (font == null || font.Contains("Symbol", StringComparison.OrdinalIgnoreCase)))
          style = style with { DrawnSize = style.DrawnSize * _SymbolSize };

        // A bullet of a symbol font lies in the area for private use, where other fonts have nothing.
        return new(new([.. EmfFace.Codes(look["text:bullet-char"] is { Length: > 0 } bullet ? bullet : "•").Select(code => code is >= 0xE000 and <= 0xF8FF ? 0x2022 : code)], style), null, default, width, align, true);
      case "text:list-level-style-image" when document.DataOf(look) is { } data && OdgPicture.Read(data) is { } picture: {
        var place = look.Child("style:list-level-properties") ?? look.Child("style:properties");
        var (pictureWidth, pictureHeight) = OdgPicture.SizeOf(picture);
        return new(new([], style), OdgPicture.Adjusted(picture, OdgStyle.Empty), (OdgUnits.Length(place?["fo:width"], pictureWidth), OdgUnits.Length(place?["fo:height"], pictureHeight)), width, align);
      }
      case "text:list-level-style-number": {
        var label = new StringBuilder(look["style:num-prefix"]);
        var shown = Math.Clamp((int)(OdgUnits.Number(look["text:display-levels"]) ?? 1), 1, level);
        for (var i = level - shown; i < level; ++i) {
          var of = _Level(numbering, i + 1);
          var number = _Number(counts[i] + (int)Math.Clamp(OdgUnits.Number(of?["text:start-value"]) ?? 1, 0, 1_000_000) - 1, of?["style:num-format"] ?? "");
          if (label.Length > (look["style:num-prefix"]?.Length ?? 0) && number != "")
            label.Append('.');
          label.Append(number);
        }

        label.Append(look["style:num-suffix"]);
        return new(new(EmfFace.Codes(label.ToString()), style), null, default, width, align);
      }
      default:
        return null;
    }
  }

  /// <summary>Writes a number the way a numbering asks for.</summary>
  private static string _Number(int number, string format) {
    if (format == "" || number <= 0)
      return format == "" ? "" : number.ToString(CultureInfo.InvariantCulture);

    switch (format) {
      case "a" or "A": {
        // After z comes aa, then bb.
        var letter = (char)(format[0] + (number - 1) % 26);
        return new(letter, Math.Min((number - 1) / 26 + 1, 100));
      }
      case "i" or "I" when number < 4000: {
        var roman = new StringBuilder();
        foreach (var (value, digits) in ((int, string)[])[(1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")])
          for (; number >= value; number -= value)
            roman.Append(digits);
        return format == "I" ? roman.ToString() : roman.ToString().ToLowerInvariant();
      }
      default:
        return number.ToString(CultureInfo.InvariantCulture);
    }
  }

  private void _Runs(OdgNode element, Dictionary<string, string> text, List<OdgRun> runs, ref bool spaces) {
    foreach (var child in element.Children)
      switch (child.Name) {
        case "": {
          // White space counts once, and not at all at the start of a paragraph.
          var characters = new StringBuilder(child.Text.Length);
          foreach (var character in child.Text) {
            var isSpace = character is ' ' or '\t' or '\r' or '\n';
            if (!isSpace || !spaces)
              characters.Append(isSpace ? ' ' : character);
            spaces = isSpace;
          }

          this._Text(characters.ToString(), text, runs);
          break;
        }
        case "text:s":
          this._Text(new(' ', (int)Math.Clamp(OdgUnits.Number(child["text:c"]) ?? 1, 0, 10000)), text, runs);
          spaces = false;
          break;
        case "text:tab" or "text:tab-stop":
          this._Codes([OdgRun.Tabulator], text, runs);
          spaces = false;
          break;
        case "text:line-break":
          this._Codes([OdgRun.Break], text, runs);
          spaces = false;
          break;
        case "text:span": {
          var own = styles.Resolve("text", child["text:style-name"]);
          var inner = new Dictionary<string, string>(text, StringComparer.Ordinal);
          OdgStyle.LayText(own.Text, inner);
          this._Runs(child, own.Text.Count == 0 ? text : inner, runs, ref spaces);

          // A span without characters still says how high an empty line is.
          if (runs.Count == 0)
            this._empty = this._Look(own.Text.Count == 0 ? text : inner);
          break;
        }
        case "text:a": {
          var link = new Dictionary<string, string>(text, StringComparer.Ordinal) { ["fo:color"] = "#000080" };
          link.Remove("style:use-window-font-color");
          link.Remove("loext:opacity");
          this._Runs(child, link, runs, ref spaces);
          break;
        }
        case "text:note" or "office:annotation" or "office:annotation-end" or "text:tracked-changes" or "text:ruby-text":
          break;
        default:
          if (fields.TryGetValue(child.Name, out var known) && (child.Name is "text:page-number" or "text:page-count" || child.AllText() == "")) {
            this._Text(known, text, runs);
            spaces = false;
          } else
            this._Runs(child, text, runs, ref spaces);
          break;
      }
  }

  private void _Text(string characters, Dictionary<string, string> text, List<OdgRun> runs) {
    switch (text.GetValueOrDefault("fo:text-transform")) {
      case "uppercase":
        characters = characters.ToUpperInvariant();
        break;
      case "lowercase":
        characters = characters.ToLowerInvariant();
        break;
      case "capitalize":
        characters = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(characters);
        break;
    }

    if (text.GetValueOrDefault("fo:font-variant") != "small-caps") {
      this._Codes(EmfFace.Codes(characters), text, runs);
      return;
    }

    // Small capitals are capitals at four fifths of the size.
    var small = this._Look(text);
    small = small with { DrawnSize = small.DrawnSize * 0.8 };
    foreach (var part in _Parted(characters, char.IsLower))
      if (char.IsLower(part[0]))
        this._Codes(EmfFace.Codes(part.ToUpperInvariant()), small, runs);
      else
        this._Codes(EmfFace.Codes(part), text, runs);
  }

  private static IEnumerable<string> _Parted(string text, Func<char, bool> kind) {
    for (int start = 0, at = 1; start < text.Length; ++at)
      if (at >= text.Length || kind(text[at]) != kind(text[start])) {
        yield return text[start..at];
        start = at;
      }
  }

  private void _Codes(int[] codes, Dictionary<string, string> text, List<OdgRun> runs) => this._Codes(codes, this._Look(text), runs);

  private void _Codes(int[] codes, OdgRunStyle look, List<OdgRun> runs) {
    if (codes.Length == 0)
      return;

    this._characters += codes.Length;
    if (this._characters > _MaximumCharacters)
      throw new System.IO.InvalidDataException($"A shape has more than {_MaximumCharacters} characters.");

    runs.Add(new(codes, look));
  }

  private OdgRunStyle _Look(Dictionary<string, string> text) {
    if (this._looks.TryGetValue(text, out var known))
      return known;

    var name = Value("style:font-name");
    var face = styles.Find("style:font-face", name) ?? styles.Find("style:font-decl", name);
    var family = Value("fo:font-family") ?? face?["svg:font-family"] ?? face?["fo:font-family"] ?? name ?? "";
    var kind = (Value("style:font-family-generic") ?? face?["style:font-family-generic"]) switch { "roman" => 0x10, "modern" => 0x30, _ => 0 };
    var weight = Value("fo:font-weight");
    var size = OdgUnits.Length(Value("fo:font-size")) is > 0 and var given ? Math.Min(given, 1e6) : 18 * OdgUnits.PerPoint;
    var (drawn, rise) = (size, 0.0);
    if (Value("style:text-position")?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } position) {
      var share = position.Length > 1 ? OdgUnits.Percent(position[1], 0.58) : position[0] is "super" or "sub" ? 0.58 : 1;


      // Where the height is left open, raised characters end about where the others do, and lowered ones too.
      rise = size * Math.Clamp(position[0] switch { "super" => 0.8 * (1 - share), "sub" => -0.2 * (1 - share), _ => OdgUnits.Percent(position[0], 0) }, -1, 1);
      drawn = size * Math.Clamp(share, 0.01, 1);
    }

    var isAutomatic = Value("style:use-window-font-color") == "true";
    var colour = isAutomatic ? null : OdgUnits.Colour(Value("fo:color"));
    if (colour is { } visible && OdgUnits.Percent(Value("loext:opacity")) is { } opacity)
      colour = visible.WithOpacity(opacity);

    return this._looks[text] = new() {
      Face = faces.Find(family.Split(';', ',')[0].Trim(' ', '\'', '"'), weight == "bold" || OdgUnits.Number(weight) >= 600, Value("fo:font-style") is "italic" or "oblique", kind),
      Size = size,
      DrawnSize = drawn,
      Rise = rise,
      Colour = colour,
      Highlight = OdgUnits.Colour(Value("fo:background-color")),
      Spacing = OdgUnits.Length(Value("fo:letter-spacing"), 0),
      Stretch = Math.Clamp(OdgUnits.Percent(Value("style:text-scale"), 1), 0.01, 100),
      IsKerned = Value("style:letter-kerning") != "false",
      Lines = (Count("style:text-underline-style", "style:text-underline-type", "style:text-underline"), Count("style:text-line-through-style", "style:text-line-through-type", "style:text-crossing-out"), Count("style:text-overline-style", "style:text-overline-type", "")),
      LineColour = OdgUnits.Colour(Value("style:text-underline-color")),
      IsOutlined = Value("style:text-outline") == "true",
      HasShadow = Value("fo:text-shadow") is { } shadow and not "none" and not ""
    };

    string? Value(string property) => text.GetValueOrDefault(property);

    int Count(string style, string type, string old) {
      if ((Value(style) ?? Value(old)) is not { } line || line is "none" or "")
        return Value(type) is "single" ? 1 : Value(type) is "double" ? 2 : 0;
      return Value(type) == "double" || line.StartsWith("double", StringComparison.Ordinal) ? 2 : 1;
    }
  }
}

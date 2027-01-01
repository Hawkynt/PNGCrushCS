using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.Png;

namespace FileFormat.Sng;

/// <summary>Builds the PNG a text describes, block by block.</summary>
internal ref struct SngCompiler(ReadOnlySpan<byte> text) {

  private const long _MaximumLong = int.MaxValue;

  private static readonly string[] _Equations = ["linear", "euler", "exponential", "hyperbolic"];

  private static readonly string[] _Options = [
    "identity", "packing", "packswap", "invert_mono", "shift", "bgr", "swap_alpha", "invert_alpha", "swap_endian", "strip_filler",
  ];

  private readonly List<PngChunk> _beforePalette = [];
  private readonly List<PngChunk> _beforePixels = [];
  private readonly List<PngChunk> _behindPixels = [];
  private readonly HashSet<string> _options = [];

  private SngTokenizer _text = new(text);
  private int _width;
  private int _height;
  private int _depth = 8;
  private PngColorType _type;
  private bool _isInterlaced;
  private byte[]? _palette;
  private byte[]? _transparency;
  private byte[]? _significant;
  private byte[]? _pixels;
  private MemoryStream? _compressed;

  private readonly bool _HasPalette => this._type == PngColorType.Palette;
  private readonly bool _HasColor => this._type is PngColorType.RGB or PngColorType.RGBA;
  private readonly bool _HasAlpha => this._type is PngColorType.RGBA or PngColorType.GrayscaleAlpha;

  /// <summary>Reads only the header.</summary>
  public ImageInfo CompileInfo() {
    this._CompileHeader();
    return new(this._width, this._height, this._depth * SngRows.SamplesOf(this._type), this._type.ToString(), "None");
  }

  /// <summary>Reads all blocks.</summary>
  public PngFile Compile() {
    this._CompileHeader();
    while (this._text.Next() is { Kind: not SngTokenKind.End } name)
      this._CompileBlock(name);

    if (this._HasPalette && this._palette == null)
      throw new InvalidDataException("SNG: a picture with a palette has no PLTE.");

    return new() {
      Width = this._width,
      Height = this._height,
      BitDepth = this._depth,
      ColorType = this._type,
      InterlaceMethod = this._isInterlaced ? PngInterlaceMethod.Adam7 : PngInterlaceMethod.None,
      PixelData = this._Rows(),
      Palette = this._palette,
      PaletteCount = (this._palette?.Length ?? 0) / 3,
      Transparency = this._transparency,
      ChunksBeforePlte = this._beforePalette.Count > 0 ? this._beforePalette : null,
      ChunksBetweenPlteAndIdat = this._beforePixels.Count > 0 ? this._beforePixels : null,
      ChunksAfterIdat = this._behindPixels.Count > 0 ? this._behindPixels : null,
    };
  }

  private readonly byte[][] _Rows() {
    if (this._pixels != null)
      return SngRows.Of(this._pixels, this._width, this._height, this._depth, this._type, this._options, this._significant);
    if (this._compressed == null)
      throw new InvalidDataException("SNG: the file has no pixels.");

    // Compressed rows are those of a PNG, filters, interlacing and all, so the PNG reader takes them.
    return PngReader.FromBytes(PngWriter.Assemble(
      this._width, this._height, this._depth, this._type, this._isInterlaced ? PngInterlaceMethod.Adam7 : PngInterlaceMethod.None,
      this._compressed.ToArray(), this._palette, (this._palette?.Length ?? 0) / 3, null
    )).PixelData!;
  }

  private void _CompileHeader() {
    this._text.Require("IHDR");
    this._text.Require("{");
    var type = 0;
    while (this._NextField() is { } field)
      switch (field.Text) {
        case "width": this._width = (int)this._text.NextInteger(1, _MaximumLong); break;
        case "height": this._height = (int)this._text.NextInteger(1, _MaximumLong); break;
        case "bitdepth": this._depth = (int)this._text.NextInteger(1, 16); break;
        case "using" or "grayscale" or "with": break;
        case "palette": type |= (int)PngColorType.Palette; break;
        case "color": type |= (int)PngColorType.RGB; break;
        case "alpha": type |= (int)PngColorType.GrayscaleAlpha; break;
        case "interlace": this._isInterlaced = true; break;
        default: throw _Unexpected(field, "IHDR");
      }

    this._type = (PngColorType)type;
    var isAllowed = this._type switch {
      PngColorType.Grayscale => this._depth is 1 or 2 or 4 or 8 or 16,
      PngColorType.Palette => this._depth is 1 or 2 or 4 or 8,
      PngColorType.RGB or PngColorType.RGBA or PngColorType.GrayscaleAlpha => this._depth is 8 or 16,
      _ => false,
    };
    if (!isAllowed || this._width == 0 || this._height == 0)
      throw new InvalidDataException($"SNG: IHDR describes no PNG: {this._width} x {this._height}, colour type {type}, {this._depth} bits.");
  }

  private void _CompileBlock(SngToken name) {
    if (name.Is("private")) {
      this._CompilePrivate();
      return;
    }

    this._text.Require("{");
    switch (name.Text) {
      case "PLTE": this._CompilePalette(); break;
      case "IMAGE": this._CompileImage(); break;
      case "IDAT":
        if (this._pixels != null)
          throw new InvalidDataException("SNG: a file has either IMAGE or IDAT.");

        this._compressed ??= new();
        this._compressed.Write(this._NextData());
        this._text.Require("}");
        break;
      case "gAMA": {
        var gamma = this._text.NextReal();
        this._text.Require("}");
        this._Add("gAMA", new SngChunkBuilder().Fixed(gamma));
        break;
      }
      case "sRGB": {
        var intent = this._text.NextInteger(0, 255);
        this._text.Require("}");
        this._Add("sRGB", new SngChunkBuilder().Byte(intent));
        break;
      }
      case "cHRM": this._CompileChromaticities(); break;
      case "iCCP": this._CompileProfile(); break;
      case "sBIT": this._CompileSignificantBits(); break;
      case "bKGD": this._CompileBackground(); break;
      case "tRNS": this._CompileTransparency(); break;
      case "hIST": this._Add("hIST", this._NumbersToEnd(ushort.MaxValue, static (chunk, value) => chunk.Short(value))); break;
      case "pHYs": this._CompileResolution(); break;
      case "oFFs": this._CompileOffset(); break;
      case "sCAL": this._CompileScale(); break;
      case "pCAL": this._CompileCalibration(); break;
      case "sPLT": this._CompileSuggestedPalette(); break;
      case "tIME": this._CompileTime(); break;
      case "tEXt" or "zTXt" or "iTXt": this._CompileText(name.Text); break;
      case "gIFg": this._CompileGifControl(); break;
      case "gIFx": this._CompileGifApplication(); break;
      default: throw new InvalidDataException($"SNG: '{name.Text}' is not a block.");
    }
  }

  // ---- what every block uses ----

  private static InvalidDataException _Unexpected(SngToken token, string block) => new($"SNG: '{token.Text}' does not belong into {block}.");

  /// <summary>Takes the name of the next field, or the end of the block, which gives nothing.</summary>
  private SngToken? _NextField() {
    var token = this._text.Next();
    return token.Kind == SngTokenKind.End ? throw new InvalidDataException("SNG: the file ends within a block.") : token.Is("}") ? null : token;
  }

  private byte[] _NextData() => this._text.NextData(this._width, this._height, this._depth == 16);

  /// <summary>Takes whole numbers in any order, each behind its name, up to the end of the block.</summary>
  /// <returns>The numbers, and nothing for those that are not there.</returns>
  private long?[] _NumbersByName(string block, long low, long high, string[] names) {
    var result = new long?[names.Length];
    while (this._NextField() is { } field) {
      var index = Array.IndexOf(names, field.Text);
      if (index < 0)
        throw _Unexpected(field, block);

      result[index] = this._text.NextInteger(low, high);
    }

    return result;
  }

  private SngChunkBuilder _NumbersToEnd(long maximum, Func<SngChunkBuilder, long, SngChunkBuilder> add) {
    var result = new SngChunkBuilder();
    while (this._NextField() is { } value)
      add(result, SngTokenizer.ParseInteger(value, 0, maximum));

    return result;
  }

  /// <summary>Puts a chunk where PNG wants it, which need not be where the text has it.</summary>
  private readonly void _Add(string type, SngChunkBuilder chunk) {
    var isBehindPixels = this._pixels != null || this._compressed != null;
    var target = type switch {
      "cHRM" or "gAMA" or "iCCP" or "sBIT" or "sRGB" => this._beforePalette,
      "bKGD" or "hIST" when this._HasPalette => this._beforePixels,
      "bKGD" or "hIST" or "pHYs" or "sPLT" or "oFFs" or "pCAL" or "sCAL" when isBehindPixels => this._beforePixels,
      _ => isBehindPixels ? this._behindPixels : this._palette != null ? this._beforePixels : this._beforePalette,
    };
    target.Add(new(type, chunk.ToArray()));
  }

  /// <summary>Adds a chunk of 16-bit samples, unless one is missing.</summary>
  private static SngChunkBuilder? _Shorts(params ReadOnlySpan<long?> values) {
    var result = new SngChunkBuilder();
    foreach (var value in values) {
      if (value is not { } number)
        return null;

      result.Short(number);
    }

    return result;
  }

  // ---- the blocks ----

  private (byte Red, byte Green, byte Blue)? _TryColor(SngToken token) {
    if (token.IsString)
      return SngColorNames.TryResolve(token.Text, out var red, out var green, out var blue)
        ? (red, green, blue)
        : throw new InvalidDataException($"SNG: '{token.Text}' is not a colour of X11.");

    return null;
  }

  private void _CompilePalette() {
    if (this._palette != null)
      throw new InvalidDataException("SNG: the file has two palettes.");

    var result = new SngChunkBuilder();
    while (this._NextField() is { } token)
      if (this._TryColor(token) is { } color)
        result.Byte(color.Red).Byte(color.Green).Byte(color.Blue);
      else if (token.Is("(")) {
        for (var i = 0; i < 3; ++i)
          result.Byte(this._text.NextInteger(0, 255));
        this._text.Require(")");
      } else
        throw _Unexpected(token, "PLTE");

    this._palette = result.ToArray();
    if (this._palette.Length is 0 or > 768)
      throw new InvalidDataException($"SNG: a palette has 1 to 256 colours, not {this._palette.Length / 3}.");
  }

  private void _CompileImage() {
    if (this._pixels != null || this._compressed != null)
      throw new InvalidDataException("SNG: the file has more than one picture.");

    while (this._NextField() is { } field)
      if (field.Is("pixels"))
        this._pixels = this._NextData();
      else if (Array.IndexOf(_Options, field.Text) >= 0)
        this._options.Add(field.Text);
      else if (!field.Is("options") && !field.Is("+"))
        throw _Unexpected(field, "IMAGE");

    this._options.Remove("identity");
    if (this._pixels == null)
      throw new InvalidDataException("SNG: IMAGE has no pixels.");
  }

  private void _CompilePrivate() {
    var name = this._text.Next();
    var type = name.Text;
    if (type.Length != 4 || !Ascii.IsValid(type) || !char.IsAsciiLetter(type[0]) || !char.IsAsciiLetter(type[1]) || !char.IsAsciiLetter(type[2]) || !char.IsAsciiLetter(type[3]))
      throw new InvalidDataException($"SNG: '{type}' is not the name of a chunk.");

    this._text.Require("{");
    var data = this._NextData();
    this._text.Require("}");

    // No reader of PNG shows a picture with an unknown chunk it has to understand. tRNS has a place of its own.
    if (type == "tRNS")
      this._transparency = data;
    else if (char.IsAsciiLetterLower(type[0]))
      this._Add(type, new SngChunkBuilder().Bytes(data));
  }

  private void _CompileChromaticities() {
    Span<double> values = stackalloc double[8];
    values.Fill(double.NaN);
    while (this._NextField() is { } field) {
      var index = field.Text switch {
        "white" => 0,
        "red" => 2,
        "green" => 4,
        "blue" => 6,
        _ => throw _Unexpected(field, "cHRM"),
      };
      this._text.Require("(");
      values[index] = this._text.NextReal();
      values[index + 1] = this._text.NextReal();
      this._text.Require(")");
    }

    var chunk = new SngChunkBuilder();
    foreach (var value in values)
      if (double.IsNaN(value))
        return;
      else
        chunk.Fixed(value);

    this._Add("cHRM", chunk);
  }

  private void _CompileProfile() {
    string? name = null;
    byte[]? profile = null;
    while (this._NextField() is { } field)
      switch (field.Text) {
        case "name": name = this._text.NextString(); break;
        case "profile": profile = this._NextData(); break;
        default: throw _Unexpected(field, "iCCP");
      }

    if (name != null && profile != null)
      this._Add("iCCP", new SngChunkBuilder().Text(name).Byte(0).Byte(0).Deflated(profile));
  }

  private void _CompileSignificantBits() {
    var values = this._NumbersByName("sBIT", 0, 16, ["red", "green", "blue", "gray", "alpha"]);
    ReadOnlySpan<long?> wanted = (this._HasColor || this._HasPalette, this._HasAlpha) switch {
      (true, true) => [values[0], values[1], values[2], values[4]],
      (true, false) => values.AsSpan(0, 3),
      (false, true) => values.AsSpan(3, 2),
      (false, false) => values.AsSpan(3, 1),
    };
    var chunk = new SngChunkBuilder();
    foreach (var value in wanted)
      if (value is not { } bits)
        return;
      else
        chunk.Byte(bits);

    this._significant = chunk.ToArray();
    this._Add("sBIT", chunk);
  }

  private void _CompileBackground() {
    var values = this._NumbersByName("bKGD", 0, ushort.MaxValue, ["red", "green", "blue", "gray", "index"]);
    var chunk = this._HasPalette ? values[4] is { } index ? new SngChunkBuilder().Byte(index) : null
      : this._HasColor ? _Shorts(values.AsSpan(0, 3))
      : _Shorts(values[3]);
    if (chunk != null)
      this._Add("bKGD", chunk);
  }

  private void _CompileTransparency() {
    if (this._HasPalette) {
      this._transparency = this._NumbersToEnd(255, static (chunk, value) => chunk.Byte(value)).ToArray();
      return;
    }

    var values = this._NumbersByName("tRNS", 0, ushort.MaxValue, ["red", "green", "blue", "gray"]);
    if (!this._HasAlpha)
      this._transparency = (this._HasColor ? _Shorts(values.AsSpan(0, 3)) : _Shorts(values[3]))?.ToArray();
  }

  private void _CompileResolution() {
    long? x = null, y = null;
    var unit = 0;
    while (this._NextField() is { } field)
      switch (field.Text) {
        case "xpixels": x = this._text.NextInteger(0, uint.MaxValue); break;
        case "ypixels": y = this._text.NextInteger(0, uint.MaxValue); break;
        case "per": break;
        case "meter": unit = 1; break;
        default: throw _Unexpected(field, "pHYs");
      }

    if (x is { } across && y is { } down)
      this._Add("pHYs", new SngChunkBuilder().Long(across).Long(down).Byte(unit));
  }

  private void _CompileOffset() {
    long? x = null, y = null;
    var unit = 0;
    while (this._NextField() is { } field)
      switch (field.Text) {
        case "xoffset": x = this._text.NextInteger(int.MinValue, int.MaxValue); break;
        case "yoffset": y = this._text.NextInteger(int.MinValue, int.MaxValue); break;
        case "unit": break;
        case "pixels": unit = 0; break;
        case "micrometers": unit = 1; break;
        default: throw _Unexpected(field, "oFFs");
      }

    if (x is { } across && y is { } down)
      this._Add("oFFs", new SngChunkBuilder().Long(across).Long(down).Byte(unit));
  }

  private void _CompileScale() {
    string? width = null, height = null;
    var unit = 0;
    while (this._NextField() is { } field)
      switch (field.Text) {
        case "unit": unit = this._text.Next().Text switch { "meter" => 1, "radian" => 2, _ => 0 }; break;
        case "width": width = this._text.Next().Text; break;
        case "height": height = this._text.Next().Text; break;
        default: throw _Unexpected(field, "sCAL");
      }

    if (width != null && height != null)
      this._Add("sCAL", new SngChunkBuilder().Byte(unit).Text(width).Byte(0).Text(height));
  }

  private void _CompileCalibration() {
    string? name = null, unit = null;
    long? x0 = null, x1 = null;
    var equation = -1;
    var parameters = new List<string>();
    var isAtEnd = false;
    while (!isAtEnd && this._NextField() is { } field)
      switch (field.Text) {
        case "name": name = this._text.NextString(); break;
        case "x0": x0 = this._text.NextInteger(int.MinValue, int.MaxValue); break;
        case "x1": x1 = this._text.NextInteger(int.MinValue, int.MaxValue); break;
        case "mapping": break;
        case "linear" or "euler" or "exponential" or "hyperbolic": equation = Array.IndexOf(_Equations, field.Text); break;
        case "unit": unit = this._text.Next().Text; break;
        case "parameters":
          while (this._NextField() is { } parameter)
            parameters.Add(parameter.Text);
          isAtEnd = true;
          break;
        default: throw _Unexpected(field, "pCAL");
      }

    if (name == null || x0 == null || x1 == null || unit == null || equation < 0 || parameters.Count > 255)
      return;

    var chunk = new SngChunkBuilder().Text(name).Byte(0).Long(x0.Value).Long(x1.Value).Byte(equation).Byte(parameters.Count).Text(unit);
    foreach (var parameter in parameters)
      chunk.Byte(0).Text(parameter);

    this._Add("pCAL", chunk);
  }

  private void _CompileSuggestedPalette() {
    string? name = null;
    var depth = 0;
    var entries = new SngChunkBuilder();
    while (this._NextField() is { } field) {
      if (field.Is("name")) {
        name = this._text.NextString();
        continue;
      }

      if (field.Is("depth")) {
        depth = (int)this._text.NextInteger(0, 16);
        if (depth is not (8 or 16))
          throw new InvalidDataException($"SNG: a suggested palette has 8 or 16 bits, not {depth}.");
        continue;
      }

      var isWide = depth == 16;
      if (this._TryColor(field) is { } color)
        entries.Sample(isWide ? color.Red * 257 : color.Red, isWide).Sample(isWide ? color.Green * 257 : color.Green, isWide).Sample(isWide ? color.Blue * 257 : color.Blue, isWide);
      else if (field.Is("(")) {
        for (var i = 0; i < 3; ++i)
          entries.Sample(this._text.NextInteger(0, isWide ? ushort.MaxValue : 255), isWide);
        this._text.Require(")");
      } else
        throw _Unexpected(field, "sPLT");

      entries.Sample(this._text.NextInteger(0, isWide ? ushort.MaxValue : 255), isWide).Short(this._text.NextInteger(0, ushort.MaxValue));
    }

    if (name != null && depth != 0)
      this._Add("sPLT", new SngChunkBuilder().Text(name).Byte(0).Byte(depth).Bytes(entries.ToArray()));
  }

  private void _CompileTime() {
    var values = this._NumbersByName("tIME", 0, ushort.MaxValue, ["year", "month", "day", "hour", "minute", "second"]);
    if (Array.IndexOf(values, null) >= 0 || Array.Exists(values[1..], static v => v > 255))
      return;

    var chunk = new SngChunkBuilder().Short(values[0]!.Value);
    foreach (var value in values.AsSpan(1))
      chunk.Byte(value!.Value);

    this._Add("tIME", chunk);
  }

  private void _CompileText(string type) {
    string? keyword = null, text = null;
    var (language, translated) = ("", "");
    var isCompressed = false;
    while (this._NextField() is { } field)
      switch (field.Text) {
        case "keyword": keyword = this._text.NextString(); break;
        case "text": text = this._text.NextString(); break;
        case "language" when type == "iTXt": language = this._text.NextString(); break;
        case "translated" when type == "iTXt": translated = this._text.NextString(); break;
        case "compressed" when type == "iTXt": isCompressed = true; break;
        default: throw _Unexpected(field, type);
      }

    if (keyword == null || text == null)
      return;

    var chunk = new SngChunkBuilder().Text(keyword).Byte(0);
    if (type == "zTXt")
      chunk.Byte(0);
    else if (type == "iTXt")
      chunk.Byte(isCompressed ? 1 : 0).Byte(0).Text(language).Byte(0).Text(translated).Byte(0);

    this._Add(type, isCompressed || type == "zTXt" ? chunk.Deflated(Encoding.Latin1.GetBytes(text)) : chunk.Text(text));
  }

  private void _CompileGifControl() {
    var (disposal, input, delay) = (0L, 0L, 0.0);
    while (this._NextField() is { } field)
      switch (field.Text) {
        case "disposal": disposal = this._text.NextInteger(0, 255); break;
        case "input": input = this._text.NextInteger(0, 255); break;
        case "delay": delay = this._text.NextReal(); break;
        default: throw _Unexpected(field, "gIFg");
      }

    this._Add("gIFg", new SngChunkBuilder().Byte(disposal).Byte(input).Short((long)Math.Clamp(Math.Round(delay * 100), 0, ushort.MaxValue)));
  }

  private void _CompileGifApplication() {
    string? identifier = null, code = null;
    byte[] data = [];
    while (this._NextField() is { } field)
      switch (field.Text) {
        case "identifier": identifier = this._text.NextString(); break;
        case "code": code = this._text.NextString(); break;
        case "data": data = this._NextData(); break;
        default: throw _Unexpected(field, "gIFx");
      }

    if (identifier?.Length == 8 && code?.Length == 3)
      this._Add("gIFx", new SngChunkBuilder().Text(identifier).Text(code).Bytes(data));
  }
}
